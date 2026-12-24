using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using mRemoteNG.Avalonia.ViewModels;
using mRemoteNG.Avalonia.ViewModels.Docking;
using mRemoteNG.Avalonia.Views.Dialogs;
using mRemoteNG.Avalonia.Views.Sessions;
using mRemoteNG.Avalonia.Views.Shell;
using mRemoteNG.Avalonia.Services;
using mRemoteNG.Core.Localization;
using mRemoteNG.Core.Settings;
using mRemoteNG.Protocols.Shell;
using mRemoteNG.Protocols.Ssh;
using Material.Icons;
using Material.Icons.Avalonia;
using ReactiveUI;
using System.Reactive.Linq;

namespace mRemoteNG.Avalonia.Views;

public partial class MainWindow : Window
{
    private static readonly GridLength DefaultTreeWidth = new(WindowLayoutState.DefaultTreeWidth);
    private static readonly GridLength DefaultBottomHeight = new(WindowLayoutState.DefaultBottomHeight);

    private TerminalView? _localTerminal;
    private InteractiveShell? _localShell;
    private DateTime _localShellStartedUtc = DateTime.MinValue;
    private DebugConsoleTraceListener? _traceListener;
    private NotifyCollectionChangedEventHandler? _sessionsHandler;
    private MainWindowViewModel? _boundViewModel;
    private readonly List<IDisposable> _vmSubscriptions = [];
    private GridLength _treeWidth = DefaultTreeWidth;
    private GridLength _bottomHeight = DefaultBottomHeight;
    private bool _bottomVisible = true;
    private bool _bottomExpanded = true;
    private WindowState _stateBeforeFullScreen = WindowState.Normal;
    private bool _closeConfirmed;
    private bool _closePromptOpen;
    private bool _exitRequested;
    private bool _startupFileOpened;
    private bool _layoutRestored;
    private PixelPoint? _normalPosition;
    private Size? _normalSize;

    public MainWindow()
    {
        InitializeComponent();
        AdaptToSize();
        DataContextChanged += OnDataContextChanged;

        // Every shortcut shown in the menus works (guarded by ShortcutPolicy), plus Ctrl+Shift+P for the palette.
        AppShortcuts.RegisterMenu(this, MainMenu);
        AppShortcuts.Register(this, new KeyGesture(Key.P, KeyModifiers.Control | KeyModifiers.Shift),
            () => (DataContext as MainWindowViewModel)?.OpenCommandPaletteCommand);

        // Enter key on quick connect textbox triggers connect
        QuickConnectHostBox.KeyDown += OnQuickConnectKeyDown;
        QuickConnectHistoryButton.Click += (_, _) => ShowQuickConnectHistory();
        ConnectionTreePane.SearchTyped += (_, text) =>
        {
            SearchBox.Focus();
            SearchBox.Text = text;
            SearchBox.CaretIndex = text.Length;
        };
        // Tunnel: the text box would otherwise handle Down/Enter before the tree sees them.
        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        if (!Design.IsDesignMode && AppServices.Provider.GetService(typeof(ToastService)) is ToastService toasts)
            Toasts.DataContext = toasts;

        MultiSshBox.AddHandler(KeyDownEvent, OnMultiSshKeyDown, RoutingStrategies.Tunnel);
        MultiSshBox.GotFocus += (_, _) => (DataContext as MainWindowViewModel)?.MultiSsh.RefreshTargets();
        SessionsMenu.SubmenuOpened += (_, _) => RebuildSessionList();
        FavoritesMenu.SubmenuOpened += (_, _) => RebuildFavorites();
        ViewMenu.SubmenuOpened += (_, _) => UpdateArrangementChecks();
        SessionArea.LayoutChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel current)
                UpdateSessionPanelVisibility(current);
        };
        PositionChanged += (_, _) => RememberNormalBounds();

        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (_startupFileOpened || DataContext is not MainWindowViewModel vm) return;
        _startupFileOpened = true;
        EnsureOnScreen();
        await vm.OpenStartupFileAsync(Program.StartupFilePath);
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || DataContext is not MainWindowViewModel vm)
            return;

        // The window's close button may only hide it; Exit and the end of the desktop session still end the app.
        if (!_exitRequested && e.CloseReason == WindowCloseReason.WindowClosing && HideInsteadOfClose?.Invoke() == true)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        // Closing can't be awaited: cancel, ask (unsaved changes, then open sessions), and close
        // again once everything is confirmed.
        e.Cancel = true;
        if (_closePromptOpen)
            return;

        _closePromptOpen = true;
        try
        {
            if (await vm.ConfirmExitAsync())
            {
                SaveLayout();
                _closeConfirmed = true;
                Close();
            }
        }
        finally
        {
            _closePromptOpen = false;
            _exitRequested = false;
        }
    }

    /// <summary>True when closing the window should hide it in the tray instead (set by the settings runtime).</summary>
    public Func<bool>? HideInsteadOfClose { get; set; }

    /// <summary>Ends the app through the normal close path (confirmations, save on exit), never only hiding the window.</summary>
    public void Exit()
    {
        // A confirmation needs a visible owner.
        if (!IsVisible)
            TrayIconService.ShowMainWindow();
        _exitRequested = true;
        Close();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            BindLayoutAndInteractions(vm);

            // Unsubscribe previous handlers to prevent leaks on DataContext change
            if (_sessionsHandler is not null)
                vm.Sessions.Sessions.CollectionChanged -= _sessionsHandler;

            _sessionsHandler = (_, _) => UpdateSessionPanelVisibility(vm);
            vm.Sessions.Sessions.CollectionChanged += _sessionsHandler;
            UpdateSessionPanelVisibility(vm);

            // Wire Trace output to Debug Console (remove previous listener)
            if (_traceListener is not null)
                Trace.Listeners.Remove(_traceListener);
            _traceListener = new DebugConsoleTraceListener(vm.DebugConsole);
            Trace.Listeners.Add(_traceListener);

        }
    }

    /// <summary>Hooks the view-only concerns of the view model: panel layout, full screen and dialogs.</summary>
    private void BindLayoutAndInteractions(MainWindowViewModel vm)
    {
        if (ReferenceEquals(_boundViewModel, vm)) return;
        foreach (var subscription in _vmSubscriptions)
            subscription.Dispose();
        _vmSubscriptions.Clear();
        if (_boundViewModel is not null)
        {
            _boundViewModel.LayoutResetRequested -= OnLayoutResetRequested;
            _boundViewModel.QuickConnectFocusRequested -= OnQuickConnectFocusRequested;
            _boundViewModel.FindConnectionRequested -= OnFindConnectionRequested;
        }
        _boundViewModel = vm;

        _vmSubscriptions.Add(vm.WhenAnyValue(x => x.IsSidebarShown).Subscribe(SetTreeVisible));
        _vmSubscriptions.Add(vm.WhenAnyValue(x => x.IsLogPanelVisible).Subscribe(SetBottomPanelVisible));
        _vmSubscriptions.Add(vm.WhenAnyValue(x => x.IsBottomPanelExpanded).Subscribe(SetBottomPanelExpanded));
        _vmSubscriptions.Add(vm.WhenAnyValue(x => x.IsFullScreen).Subscribe(SetFullScreen));
        // The local terminal starts when its tab is shown, and again if that shell has died.
        _vmSubscriptions.Add(vm.WhenAnyValue(x => x.BottomTab, x => x.IsBottomPanelExpanded, x => x.IsLogPanelVisible)
            .Subscribe(state =>
            {
                if (state is { Item1: BottomPanelTab.Terminal, Item2: true, Item3: true })
                    Dispatcher.UIThread.Post(EnsureLocalTerminal);
            }));
        vm.LayoutResetRequested += OnLayoutResetRequested;
        vm.QuickConnectFocusRequested += OnQuickConnectFocusRequested;
        vm.FindConnectionRequested += OnFindConnectionRequested;
        TreeMoreButton.Flyout = ConnectionTreeView.CreateMoreActionsMenu(vm.ConnectionTree);
        vm.Palette.Commands = () => PaletteCommands();
        vm.Sessions.PanelChooser = ChoosePanelAsync;
        vm.PanelNamePrompt = AskPanelNameAsync;

        if (!_layoutRestored)
        {
            _layoutRestored = true;
            RestoreLayoutFromSettings(vm);
        }

        _vmSubscriptions.Add(vm.ConnectionTree.EditNode.RegisterHandler(async context =>
        {
            var dialog = new ConnectionDialog(context.Input);
            context.SetOutput(await dialog.ShowDialog<bool>(this));
        }));
        _vmSubscriptions.Add(vm.ConnectionTree.Confirm.RegisterHandler(async context =>
        {
            var (title, message) = context.Input;
            context.SetOutput(await MessageDialog.ConfirmAsync(this, title, message, Localizer.Get("Delete"), Localizer.Get("_Cancel"),
                confirmIsDefault: false));
        }));
    }

    private void SetTreeVisible(bool visible)
    {
        var column = MainGrid.ColumnDefinitions[0];
        if (!visible && column.Width.Value > 0)
            _treeWidth = column.Width; // remember a splitter-resized width
        column.Width = visible ? _treeWidth : new GridLength(0);
        MainGrid.ColumnDefinitions[1].Width = visible ? new GridLength(4) : new GridLength(0);
        TreePanel.IsVisible = visible;
        TreeSplitter.IsVisible = visible;
    }

    private void SetBottomPanelVisible(bool visible)
    {
        _bottomVisible = visible;
        ApplyBottomPanelLayout();
    }

    private void SetBottomPanelExpanded(bool expanded)
    {
        _bottomExpanded = expanded;
        ApplyBottomPanelLayout();
    }

    /// <summary>
    /// The bottom row: hidden (View ▸ Log Panel off), collapsed to its 32 px header (Ctrl+J) or expanded to the
    /// remembered height. A splitter-resized height is remembered whenever the panel stops being expanded.
    /// </summary>
    private void ApplyBottomPanelLayout()
    {
        var row = MainGrid.RowDefinitions[2];
        if (row.Height is { IsAbsolute: true, Value: > 0 } && BottomSplitter.IsVisible)
            _bottomHeight = row.Height;

        var expanded = _bottomVisible && _bottomExpanded;
        row.Height = !_bottomVisible ? new GridLength(0) : expanded ? _bottomHeight : GridLength.Auto;
        MainGrid.RowDefinitions[1].Height = expanded ? new GridLength(4) : new GridLength(0);
        BottomPanel.IsVisible = _bottomVisible;
        BottomSplitter.IsVisible = expanded;
    }

    private void SetFullScreen(bool fullScreen)
    {
        if (fullScreen && WindowState != WindowState.FullScreen)
        {
            _stateBeforeFullScreen = WindowState;
            WindowState = WindowState.FullScreen;
        }
        else if (!fullScreen && WindowState == WindowState.FullScreen)
        {
            WindowState = _stateBeforeFullScreen;
        }
    }

    protected override void OnPropertyChanged(global::Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Keep the menu check mark right when the window manager leaves full screen.
        if (change.Property == WindowStateProperty && DataContext is MainWindowViewModel vm)
            vm.IsFullScreen = WindowState == WindowState.FullScreen;
        if (change.Property == ClientSizeProperty)
        {
            RememberNormalBounds();
            AdaptToSize();
        }
        if (change.Property == DataContextProperty)
            AdaptToSize();
    }

    /// <summary>Below this width the header drops names and key hints.</summary>
    internal const double CompactWidth = 1100;

    /// <summary>Below this width the connection tree no longer fits beside a session.</summary>
    internal const double NarrowWidth = 760;

    internal const double TinyWidth = 600;

    /// <summary>
    /// Fits the shell to the window: width classes for the styles, the sidebar on demand in a narrow window, and
    /// side panels that never take most of it. The saved panel sizes are not touched.
    /// </summary>
    private void AdaptToSize()
    {
        // The base constructor sets the size before the content exists.
        if (MainGrid is null || ClientSize.Width <= 0 || ClientSize.Height <= 0)
            return;
        var compact = ClientSize.Width < CompactWidth;
        var narrow = ClientSize.Width < NarrowWidth;
        Classes.Set("compact", compact);
        Classes.Set("narrow", narrow);
        Classes.Set("tiny", ClientSize.Width < TinyWidth);
        MainGrid.ColumnDefinitions[0].MaxWidth = Math.Max(200, ClientSize.Width * 0.6);
        MainGrid.RowDefinitions[2].MaxHeight = Math.Max(80, ClientSize.Height * (ClientSize.Height < 600 ? 0.3 : 0.6));
        if (ExternalTools.DataContext is ExternalToolsToolbarViewModel tools)
            tools.Room = narrow ? ExternalToolsRoom.MenuOnly : compact ? ExternalToolsRoom.IconsOnly : ExternalToolsRoom.Full;
        if (DataContext is MainWindowViewModel vm)
            vm.IsNarrow = narrow;
    }

    private void OnLayoutResetRequested(object? sender, EventArgs e)
    {
        _treeWidth = DefaultTreeWidth;
        SetTreeVisible((DataContext as MainWindowViewModel)?.IsSidebarShown ?? true);
        BottomSplitter.IsVisible = false; // do not remember the current height
        _bottomHeight = DefaultBottomHeight;
        if (DataContext is MainWindowViewModel vm)
            vm.IsBottomPanelExpanded = true;
        _bottomExpanded = true;
        SetBottomPanelVisible(true);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is MainWindowViewModel sessionsVm && SessionKeyboard.Handle(sessionsVm.Sessions, e))
            e.Handled = true;
    }

    /// <summary>Empty state ▸ Quick connect: the header's address field, or the dialog when the header is hidden.</summary>
    private void OnQuickConnectFocusRequested(object? sender, EventArgs e)
    {
        if (HeaderBar.IsVisible && QuickConnectHostBox.IsEffectivelyVisible)
        {
            QuickConnectHostBox.Focus();
            QuickConnectHostBox.SelectAll();
        }
        else if (DataContext is MainWindowViewModel vm)
        {
            vm.OpenQuickConnectDialogCommand.Execute().Subscribe(_ => { }, _ => { });
        }
    }

    /// <summary>View ▸ Find Connection (Ctrl+F): the tree's search box.</summary>
    private void OnFindConnectionRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The command palette's commands: every menu command (not toggles of dynamic lists), with its shortcut.</summary>
    private IEnumerable<PaletteCommand> PaletteCommands()
    {
        foreach (var (item, path) in AppShortcuts.MenuItems(MainMenu))
        {
            if (item.Command is not { } command || path.Count == 0 || item.Items.Count > 0)
                continue;
            var label = AppShortcuts.HeaderText(item);
            if (path.Count > 1)
                label = string.Join(" ▸ ", path.Skip(1).Append(label));
            var icon = item.Icon is MaterialIcon glyph ? glyph.Kind : MaterialIconKind.ChevronRight;
            yield return new PaletteCommand(label, path[0], item.InputGesture is { } gesture ? AppShortcuts.Format(gesture) : null,
                command, item.CommandParameter, icon);
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is MainWindowViewModel vm)
        {
            vm.ConnectionTree.SearchFilter = string.Empty;
            e.Handled = true;
        }
        else if (ConnectionTreePane.HandleSearchKey(e))
        {
            // Down moves into the results, Enter connects the selected match.
            e.Handled = true;
        }
    }

    private void EnsureLocalTerminal()
    {
        if (_localShell is { IsRunning: true })
            return;
        // A shell that dies as it starts must not be relaunched by the layout pass that follows.
        if (DateTime.UtcNow - _localShellStartedUtc < TimeSpan.FromSeconds(1))
            return;

        _localShell?.Dispose();
        _localShell = null;
        _localShellStartedUtc = DateTime.UtcNow;

        _localTerminal ??= new TerminalView();
        if (!ReferenceEquals(LocalTerminalHost.Child, _localTerminal))
            LocalTerminalHost.Child = _localTerminal;

        try
        {
            // After the view is in the tree, so the shell starts at the panel's real size.
            _localShell = InteractiveShell.Start(_localTerminal);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Could not start the local shell: {ex}");
            _localTerminal.Write($"Could not start a shell: {ex.Message}\r\n");
        }
        _localTerminal.Focus();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        // Clean up trace listener
        if (_traceListener is not null)
            Trace.Listeners.Remove(_traceListener);

        _localShell?.Dispose();
    }

    private void UpdateSessionPanelVisibility(MainWindowViewModel vm)
    {
        // The empty state only while nothing is open and there is at most one docked panel.
        var showArea = vm.Sessions.Sessions.Count > 0 || vm.Sessions.Panels.Count(p => !p.IsFloating) > 1;
        if (!showArea && !EmptySessionsPanel.IsVisible)
            vm.RefreshHomeCards();
        EmptySessionsPanel.IsVisible = !showArea;
        SessionArea.IsVisible = showArea;
    }

    // ── Sessions, panels, favorites ───────────────────────────────────────

    /// <summary>Legacy frmChoosePanel, used by "Connect to panel" and "always show panel selection".</summary>
    private async Task<string?> ChoosePanelAsync(IReadOnlyList<string> panels, string suggestion)
    {
        if (!IsVisible) return suggestion;
        return await new ChoosePanelDialog(panels, suggestion).ShowDialog<string?>(this);
    }

    /// <summary>Sessions ▸ New Panel…: the name of the new panel (like "Move to Panel ▸ New Panel…").</summary>
    private async Task<string?> AskPanelNameAsync(string suggestion)
    {
        if (!IsVisible) return suggestion;
        return await new TextPromptDialog(Localizer.Get("NewPanel"), Localizer.Get("PanelName", "Panel name") + ":", false, null, suggestion)
            .ShowDialog<string?>(this);
    }

    /// <summary>Lists the open sessions (grouped by panel) at the end of the Sessions menu.</summary>
    public void RebuildSessionList()
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var items = SessionsMenu.Items;
        var start = items.IndexOf(SessionListSeparator) + 1;
        while (items.Count > start)
            items.RemoveAt(items.Count - 1);

        var dock = vm.Sessions;
        var panels = dock.Panels.Where(p => p.Sessions.Count > 0).ToList();
        if (panels.Count == 0)
        {
            items.Add(new MenuItem { Header = Localizer.Menu("NoOpenSessions"), IsEnabled = false });
            return;
        }

        var showGroupHeaders = panels.Count(p => !p.IsSplitPanel) > 1;
        foreach (var panel in panels)
        {
            if (showGroupHeaders && !panel.IsSplitPanel)
                items.Add(new MenuItem { Header = panel.Name, IsEnabled = false, FontWeight = global::Avalonia.Media.FontWeight.Bold });
            for (var i = 0; i < panel.Sessions.Count; i++)
            {
                var session = panel.Sessions[i];
                var item = new MenuItem
                {
                    Header = session.Title,
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = ReferenceEquals(dock.ActiveSession, session),
                };
                if (ReferenceEquals(panel, dock.ActivePanel) && i < 9)
                    item.InputGesture = new KeyGesture(Key.D1 + i, KeyModifiers.Control);
                item.Click += (_, _) => dock.ActiveSession = session;
                items.Add(item);
            }
        }
    }

    /// <summary>The Favorites menu: every connection with Favorite set, refreshed when it opens.</summary>
    public void RebuildFavorites()
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var items = FavoritesMenu.Items;
        items.Clear();
        var favorites = vm.GetFavorites();
        if (favorites.Count == 0)
        {
            items.Add(new MenuItem { Header = Localizer.Menu("NoFavorites"), IsEnabled = false });
            return;
        }

        foreach (var connection in favorites)
        {
            var item = new MenuItem
            {
                Header = connection.Name,
                Icon = new MaterialIcon
                {
                    Kind = ProtocolVisuals.IconForConnection(connection),
                    Foreground = ProtocolVisuals.BrushFor(connection.Protocol),
                },
            };
            ToolTip.SetTip(item, $"{connection.Protocol} {connection.Hostname}");
            item.Click += async (_, _) => await vm.ConnectFavoriteAsync(connection);
            items.Add(item);
        }
    }

    private void UpdateArrangementChecks()
    {
        if (DataContext is not MainWindowViewModel vm) return;
        ArrangeTabbedItem.IsChecked = vm.Sessions.Arrangement == PanelArrangement.Tabbed;
        ArrangeSideBySideItem.IsChecked = vm.Sessions.Arrangement == PanelArrangement.SideBySide;
        ArrangeStackedItem.IsChecked = vm.Sessions.Arrangement == PanelArrangement.Stacked;
        ArrangeSplitVerticalItem.IsChecked = vm.Sessions.Arrangement == PanelArrangement.SplitVertical;
        ArrangeSplitHorizontalItem.IsChecked = vm.Sessions.Arrangement == PanelArrangement.SplitHorizontal;
    }

    private async void OnMultiSshKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var multiSsh = vm.MultiSsh;
        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                await multiSsh.SendCommandAsync();
                break;
            case Key.Up when e.KeyModifiers == KeyModifiers.None:
                e.Handled = multiSsh.NavigateHistory(-1);
                MultiSshBox.CaretIndex = MultiSshBox.Text?.Length ?? 0;
                break;
            case Key.Down when e.KeyModifiers == KeyModifiers.None:
                e.Handled = multiSsh.NavigateHistory(+1);
                MultiSshBox.CaretIndex = MultiSshBox.Text?.Length ?? 0;
                break;
            case >= Key.A and <= Key.Z when e.KeyModifiers == KeyModifiers.Control && e.Key != Key.V:
                // Like the legacy toolbar: Ctrl+letter goes to the sessions (Ctrl+C interrupts), except paste.
                e.Handled = true;
                await multiSsh.SendControlAsync((char)('A' + (e.Key - Key.A)));
                break;
        }
    }

    // ── Layout persistence ────────────────────────────────────────────────

    /// <summary>The current layout: window placement, side panels, toolbars and session panels.</summary>
    public WindowLayoutState CaptureLayout()
    {
        RememberNormalBounds();
        SessionArea.CaptureWeights();
        var vm = DataContext as MainWindowViewModel;
        var state = new WindowLayoutState
        {
            X = _normalPosition?.X,
            Y = _normalPosition?.Y,
            Width = _normalSize?.Width ?? (double.IsFinite(Width) ? Width : WindowLayoutState.DefaultWidth),
            Height = _normalSize?.Height ?? (double.IsFinite(Height) ? Height : WindowLayoutState.DefaultHeight),
            WindowState = (WindowState == WindowState.FullScreen ? _stateBeforeFullScreen : WindowState) == WindowState.Maximized
                ? "Maximized"
                : "Normal",
            TreeVisible = vm?.IsConnectionTreeVisible ?? true,
            LogVisible = vm?.IsLogPanelVisible ?? true,
            TreeWidth = CurrentTreeWidth().Value,
            BottomHeight = CurrentBottomHeight().Value,
            MultiSshToolbarVisible = vm?.IsMultiSshToolbarVisible ?? false,
        };
        vm?.Sessions.CaptureLayout(state);
        return state;
    }

    /// <summary>Applies a saved layout; the window placement only when <paramref name="placement"/> is set.</summary>
    public void ApplyLayout(WindowLayoutState state, bool placement = true)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        if (placement)
        {
            Width = state.Width;
            Height = state.Height;
            _normalSize = new Size(state.Width, state.Height);
            if (state is { X: { } x, Y: { } y })
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint(x, y);
                _normalPosition = Position;
            }
            if (state.WindowState == "Maximized")
                WindowState = WindowState.Maximized;
        }

        // Collapse first (re-applies the sizes even when the visibility flag does not change).
        SetTreeVisible(false);
        SetBottomPanelVisible(false);
        BottomSplitter.IsVisible = false; // keep the saved height, not the current one
        _treeWidth = new GridLength(state.TreeWidth);
        _bottomHeight = new GridLength(state.BottomHeight);
        vm.IsConnectionTreeVisible = state.TreeVisible;
        vm.IsLogPanelVisible = state.LogVisible;
        SetTreeVisible(vm.IsSidebarShown);
        SetBottomPanelVisible(state.LogVisible);
        vm.IsMultiSshToolbarVisible = state.MultiSshToolbarVisible;
        vm.Sessions.ApplyLayout(state);
    }

    /// <summary>Stores the layout in the settings (called when the window closes).</summary>
    public void SaveLayout()
    {
        try
        {
            var json = CaptureLayout().ToJson();
            AppServices.GetRequired<AppSettingsService>().Update(s => s.WindowLayout = json);
        }
        catch (Exception ex)
        {
            (DataContext as MainWindowViewModel)?.LogPanel.Log($"Could not save the window layout: {ex.Message}", LogLevel.Warning);
        }
    }

    /// <summary>Restores the layout saved in the settings (at startup).</summary>
    public void RestoreLayoutFromSettings(MainWindowViewModel vm)
    {
        try
        {
            // /resetpanels starts with the default layout; /resetpos keeps the panels but not the window placement.
            var arguments = AppServices.Provider.GetService(typeof(mRemoteNG.Core.App.StartupArguments)) as mRemoteNG.Core.App.StartupArguments;
            if (arguments?.ResetPanels == true)
                return;
            var json = AppServices.GetRequired<AppSettingsService>().Current.WindowLayout;
            if (WindowLayoutState.FromJson(json) is { } state)
                ApplyLayout(state, placement: arguments?.ResetWindowPosition != true);
        }
        catch (Exception ex)
        {
            vm.LogPanel.Log($"Could not restore the window layout: {ex.Message}", LogLevel.Warning);
        }
    }

    private GridLength CurrentTreeWidth()
    {
        var width = MainGrid.ColumnDefinitions[0].Width;
        return TreePanel.IsVisible && width.Value > 0 ? width : _treeWidth;
    }

    private GridLength CurrentBottomHeight()
    {
        var height = MainGrid.RowDefinitions[2].Height;
        return BottomSplitter.IsVisible && height is { IsAbsolute: true, Value: > 0 } ? height : _bottomHeight;
    }

    private void RememberNormalBounds()
    {
        if (WindowState != WindowState.Normal || !IsVisible) return;
        _normalPosition = Position;
        if (ClientSize.Width > 0 && ClientSize.Height > 0)
            _normalSize = ClientSize;
    }

    /// <summary>Moves a restored window back onto a screen when its saved position is off every screen.</summary>
    private void EnsureOnScreen()
    {
        if (Screens is null || Screens.ScreenCount == 0) return;
        if (Screens.ScreenFromWindow(this) is null && Screens.Primary is { } primary)
        {
            var area = primary.WorkingArea;
            Position = new PixelPoint(
                area.X + Math.Max(0, (area.Width - (int)Bounds.Width) / 2),
                area.Y + Math.Max(0, (area.Height - (int)Bounds.Height) / 2));
        }
    }

    /// <summary>The addresses used before, below the address bar; choosing one connects to it.</summary>
    private void ShowQuickConnectHistory()
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var address in vm.QuickConnectHistory.Addresses)
        {
            var (_, protocol, _) = MainWindowViewModel.ParseQuickConnectInput(address, vm.QuickConnectProtocol);
            var item = new MenuItem
            {
                // A text block: "_" in a host name is not an access key.
                Header = new TextBlock { Text = address },
                Icon = new Material.Icons.Avalonia.MaterialIcon
                {
                    [!Material.Icons.Avalonia.MaterialIcon.KindProperty] = new global::Avalonia.Data.Binding
                    {
                        Source = protocol,
                        Converter = Converters.ProtocolConverters.Icon,
                    },
                },
            };
            item.Click += async (_, _) => await vm.QuickConnectToAsync(address);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = Localizer.Get("ClearQuickConnectHistory") };
        clear.Click += (_, _) => vm.QuickConnectHistory.Clear();
        menu.Items.Add(clear);
        menu.ShowAt(QuickConnectBar);
    }

    private void OnQuickConnectKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && vm.HasQuickConnectHistory)
        {
            ShowQuickConnectHistory();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            vm.QuickConnectCommand.Execute().Subscribe(_ => { }, _ => { });
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !string.IsNullOrEmpty(vm.QuickConnectHost))
        {
            vm.QuickConnectHost = string.Empty;
            e.Handled = true;
        }
    }

    /// <summary>The log shown in the bottom panel (Log or Debug Console).</summary>
    private LogDockableBase? SelectedLog(MainWindowViewModel vm) => vm.BottomTab switch
    {
        BottomPanelTab.Log => vm.LogPanel,
        BottomPanelTab.Debug => vm.DebugConsole,
        _ => null,
    };

    private async void OnCopyLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || SelectedLog(vm) is not { } log) return;
        if (Clipboard is not null)
            await Clipboard.SetTextAsync(LogView.Format(log));
    }

    private void OnClearLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            SelectedLog(vm)?.Clear();
    }
}

/// <summary>Bridges System.Diagnostics.Trace to the Debug Console panel.</summary>
internal sealed class DebugConsoleTraceListener(DebugConsoleDockable console) : TraceListener
{
    public override void Write(string? message)
    {
        if (!string.IsNullOrEmpty(message))
            console.Log(message);
    }

    public override void WriteLine(string? message)
    {
        if (!string.IsNullOrEmpty(message))
            console.Log(message);
    }
}
