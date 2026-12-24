using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using mRemoteNG.Core.Container;
using mRemoteNG.Core.Localization;

namespace mRemoteNG.Avalonia.Services;

/// <summary>
/// Manages the system tray icon using Avalonia's built-in TrayIcon.
/// Works on Windows, Linux (StatusNotifierItem), and macOS (NSStatusItem).
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private TrayIcon? _trayIcon;

    public void Initialize(string tooltip)
    {
        _trayIcon = new TrayIcon
        {
            Icon = IconService.GetAppIcon(),
            ToolTipText = tooltip,
            IsVisible = true,
            Menu = BuildMenu(),
        };

        _trayIcon.Clicked += OnTrayIconClicked;
    }

    private NativeMenu BuildMenu()
    {
        var menu = new NativeMenu();

        var showItem = new NativeMenuItem(Localizer.Get("ShowMRemoteNG"));
        showItem.Click += (_, _) => ShowMainWindow();
        menu.Add(showItem);

        // Filled when the menu opens (legacy tray menu "Connections").
        var connectionsItem = new NativeMenuItem(Localizer.Get("Connections")) { Menu = new NativeMenu() };
        menu.Add(connectionsItem);
        UpdateConnections(connectionsItem);
        menu.NeedsUpdate += (_, _) => UpdateConnections(connectionsItem);

        var quickConnectItem = new NativeMenuItem(Localizer.Get("QuickConnect") + "...");
        quickConnectItem.Click += async (_, _) =>
        {
            // The owner must be visible; it may be hidden in the tray.
            ShowMainWindow();
            var owner = GetMainWindow();
            if (owner is null) return;
            var dialog = new Views.Dialogs.QuickConnectDialog();
            await dialog.ShowDialog(owner);
        };
        menu.Add(quickConnectItem);

        menu.Add(new NativeMenuItemSeparator());

        var exitItem = new NativeMenuItem(Localizer.Get("Exit"));
        exitItem.Click += (_, _) => RequestExit();
        menu.Add(exitItem);

        return menu;
    }

    private void OnTrayIconClicked(object? sender, EventArgs e) => ShowMainWindow();

    /// <summary>
    /// Exits through the main window's normal close path, so exit confirmation and
    /// save-on-exit still run. The window is shown first because a confirmation dialog needs a visible owner.
    /// </summary>
    private static void RequestExit()
    {
        var window = GetMainWindow();
        if (window is null)
        {
            Environment.Exit(0);
            return;
        }

        if (window is Views.MainWindow main)
            main.Exit();
        else
            window.Close();
    }

    /// <summary>More than this many connections in one folder are left out: tray menus do not scroll well.</summary>
    private const int MaxItemsPerFolder = 40;

    /// <summary>Lists the connection tree: folders as submenus, each connection opening (or showing) its session.</summary>
    private static void UpdateConnections(NativeMenuItem parent)
    {
        var tree = (GetMainWindow()?.DataContext as ViewModels.MainWindowViewModel)?.ConnectionTree;
        parent.Menu = tree?.Root is { } root ? BuildFolder(root, tree) : new NativeMenu();
        parent.IsEnabled = parent.Menu.Items.Count > 0;
    }

    internal static NativeMenu BuildFolder(ContainerInfo folder, ViewModels.ConnectionTreeViewModel tree)
    {
        var menu = new NativeMenu();
        foreach (var node in folder.Children.Take(MaxItemsPerFolder))
        {
            var item = new NativeMenuItem(node.Name);
            if (node is ContainerInfo child)
            {
                item.Menu = BuildFolder(child, tree);
                item.IsEnabled = item.Menu.Items.Count > 0;
            }
            else
            {
                item.Click += async (_, _) =>
                {
                    ShowMainWindow();
                    await tree.ConnectAsync(node, null);
                };
            }
            menu.Add(item);
        }
        return menu;
    }

    /// <summary>Restores the main window (e.g. after it was minimised to the tray).</summary>
    public static void ShowMainWindow()
    {
        var window = GetMainWindow();
        if (window is null) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private static Window? GetMainWindow() =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public void SetTooltip(string tooltip)
    {
        if (_trayIcon is not null)
            _trayIcon.ToolTipText = tooltip;
    }

    public bool IsVisible => _trayIcon?.IsVisible ?? false;

    public void SetVisible(bool visible)
    {
        if (_trayIcon is not null)
            _trayIcon.IsVisible = visible;
    }

    public void Dispose()
    {
        _trayIcon?.Dispose();
        _trayIcon = null;
    }
}
