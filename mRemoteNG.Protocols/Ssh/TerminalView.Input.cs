using System.Numerics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using mRemoteNG.Core.Localization;
using mRemoteNG.Core.Settings;
using mRemoteNG.Protocols.Ssh.Terminal;

namespace mRemoteNG.Protocols.Ssh;

/// <summary>Keyboard, clipboard, mouse, scrolling, context menu and input-method support.</summary>
public sealed partial class TerminalView
{
    private const int WheelLines = 3;
    private const double ScrollBarWidth = 6;
    private const double ScrollBarHitWidth = 12;
    private const double MinThumbHeight = 24;

    // Created on first use: cursors need a running platform, a terminal without a window does not.
    private static readonly Lazy<Cursor> IbeamCursor = new(() => new Cursor(StandardCursorType.Ibeam));
    private static readonly Lazy<Cursor> HandCursor = new(() => new Cursor(StandardCursorType.Hand));
    private static readonly Lazy<Cursor> ArrowCursor = new(() => new Cursor(StandardCursorType.Arrow));

    /// <summary>The modifier of the platform's own shortcuts: Cmd on macOS, where Ctrl belongs to the shell.</summary>
    private static readonly KeyModifiers CopyModifiers =
        OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control | KeyModifiers.Shift;

    private static readonly KeyModifiers ZoomModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>The text selected last in any terminal: what a middle click pastes on Linux (X11's primary selection).</summary>
    private static string s_primarySelection = string.Empty;

    private TerminalTextInputClient? _inputClient;
    private int _mouseButtons;
    private bool _suppressNextTextInput;
    private bool _pointerOverScrollBar;
    private double? _thumbDragOffset;
    private (long Line, int Start, int End)? _hoveredLink;

    /// <summary>
    /// Asked before several lines are pasted into a program that would run them one by one; set by the application.
    /// </summary>
    public static Func<TerminalView, string, Task<bool>>? ConfirmPaste { get; set; }

    private void InitializeInput()
    {
        // Input methods (CJK, dead keys, emoji pickers) place their window at the cursor.
        AddHandler(TextInputMethodClientRequestedEvent, (_, e) =>
        {
            if (!IsFromFindBar(e))
                e.Client = _inputClient ??= new TerminalTextInputClient(this);
        });
    }

    // ── Focus ──────────────────────────────────────────────────────────────

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        FocusChanged();
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        FocusChanged();
    }

    private void FocusChanged()
    {
        bool report;
        lock (_lock)
            report = _screen.FocusReporting;
        if (report)
            DataToSend?.Invoke(this, Encoding.ASCII.GetBytes(IsFocused ? "\x1b[I" : "\x1b[O"));
        RestartBlink();
        InvalidateVisual();
    }

    // ── Keyboard ───────────────────────────────────────────────────────────

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsFromFindBar(e))
        {
            base.OnKeyDown(e);
            return;
        }

        _suppressNextTextInput = false;
        if (HandleViewKey(e))
        {
            e.Handled = true;
            return;
        }

        bool applicationCursor;
        lock (_lock)
            applicationCursor = _screen.ApplicationCursorKeys;

        var sequence = TerminalKeyEncoder.Encode(e.Key, e.KeyModifiers, applicationCursor);
        if (sequence is not null)
        {
            // Some platforms also raise TextInput for Ctrl/Alt combinations; drop that duplicate.
            _suppressNextTextInput = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0;
            Send(sequence);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    /// <summary>The keys the terminal keeps for itself instead of sending them.</summary>
    private bool HandleViewKey(KeyEventArgs e)
    {
        if (e.KeyModifiers == CopyModifiers)
        {
            switch (e.Key)
            {
                case Key.C: _ = CopySelectionAsync(); return true;
                case Key.V: _ = PasteAsync(); return true;
                case Key.F: OpenFind(); return true;
                case Key.A: SelectAll(); return true;
            }
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Insert)
        {
            _ = CopySelectionAsync();
            return true;
        }

        if (e.KeyModifiers == KeyModifiers.Shift)
        {
            switch (e.Key)
            {
                case Key.Insert: _ = PasteAsync(); return true;
                case Key.PageUp: ScrollView(TerminalRows - 1); return true;
                case Key.PageDown: ScrollView(-(TerminalRows - 1)); return true;
                case Key.Home when !AlternateScreenActive(): ScrollView(int.MaxValue); return true;
                case Key.End when !AlternateScreenActive(): ScrollView(int.MinValue); return true;
            }
        }

        // Ctrl+plus is Ctrl+Shift+= on many layouts, so Shift is allowed there (but Ctrl+Shift+minus is ^_).
        if ((e.KeyModifiers & ~KeyModifiers.Shift) == ZoomModifier && e.Key is Key.OemPlus or Key.Add
            && (e.KeyModifiers & ZoomModifier) != 0)
        {
            Zoom(+1);
            return true;
        }
        if (e.KeyModifiers == ZoomModifier)
        {
            switch (e.Key)
            {
                case Key.OemMinus or Key.Subtract: Zoom(-1); return true;
                case Key.D0 or Key.NumPad0: Zoom(0); return true;
            }
        }
        return false;
    }

    private bool AlternateScreenActive()
    {
        lock (_lock)
            return _screen.IsAlternateScreen;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (IsFromFindBar(e))
        {
            base.OnTextInput(e);
            return;
        }
        if (_suppressNextTextInput)
        {
            _suppressNextTextInput = false;
            e.Handled = true;
            return;
        }
        if (!string.IsNullOrEmpty(e.Text))
        {
            Send(e.Text);
            e.Handled = true;
        }
        base.OnTextInput(e);
    }

    private void Send(string text)
    {
        lock (_lock)
        {
            _scrollOffset = 0;
            ClearSelection();
        }
        if (_blinkTimer.IsEnabled)
            RestartBlink(); // stays on while typing
        InvalidateVisual();
        DataToSend?.Invoke(this, Encoding.UTF8.GetBytes(text));
    }

    // ── Clipboard ──────────────────────────────────────────────────────────

    public async Task PasteAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
            await PasteTextAsync(await clipboard.GetTextAsync());
    }

    internal async Task PasteTextAsync(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        text = text.Replace("\r\n", "\r").Replace('\n', '\r');
        bool bracketed;
        lock (_lock)
            bracketed = _screen.BracketedPaste;

        if (bracketed)
        {
            Send("\x1b[200~" + text.Replace("\x1b", "") + "\x1b[201~");
            return;
        }

        if (_options.ConfirmMultiLinePaste && ConfirmPaste is { } confirm && text.TrimEnd('\r').Contains('\r')
            && !await confirm(this, text.Replace('\r', '\n')))
        {
            return;
        }
        Send(text);
    }

    public async Task CopySelectionAsync()
    {
        string text;
        lock (_lock)
            text = GetSelectedText();
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (!string.IsNullOrEmpty(text) && clipboard is not null)
            await clipboard.SetTextAsync(text);
    }

    /// <summary>A finished selection becomes the primary selection, and goes to the clipboard when the user wants that.</summary>
    private void SelectionFinished()
    {
        lock (_lock)
        {
            var text = GetSelectedText();
            if (text.Length == 0)
                return;
            s_primarySelection = text;
        }
        if (_options.CopyOnSelect)
            _ = CopySelectionAsync();
    }

    // ── Mouse ──────────────────────────────────────────────────────────────

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (IsFromFindBar(e))
            return;
        Focus();
        var point = e.GetCurrentPoint(this);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (point.Properties.IsLeftButtonPressed && IsOverScrollBar(point.Position))
        {
            BeginThumbDrag(point.Position.Y);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (MouseTrackingActive() && !shift)
        {
            int button = point.Properties.IsRightButtonPressed ? 2
                : point.Properties.IsMiddleButtonPressed ? 1
                : 0;
            _mouseButtons |= 1 << button;
            ReportMouse(button, point.Position, released: false);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (point.Properties.IsLeftButtonPressed)
        {
            if (e.KeyModifiers.HasFlag(ZoomModifier) && FindLink(point.Position) is { } link)
            {
                OpenLink(link.Uri);
                e.Handled = true;
                return;
            }
            BeginSelection(point.Position, e.ClickCount, extend: shift);
            e.Pointer.Capture(this);
        }
        else if (point.Properties.IsMiddleButtonPressed)
        {
            _ = OperatingSystem.IsLinux() && s_primarySelection.Length > 0 ? PasteTextAsync(s_primarySelection) : PasteAsync();
        }
        else if (point.Properties.IsRightButtonPressed)
        {
            RightClick(point.Position, e.KeyModifiers);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (IsFromFindBar(e))
            return;
        var point = e.GetCurrentPoint(this);

        if (_thumbDragOffset is not null)
        {
            DragThumb(point.Position.Y);
            return;
        }

        if (_mouseButtons != 0 || (MouseTrackingActive() && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !_selecting))
        {
            bool motion;
            lock (_lock)
                motion = _screen.MouseMoveTracking || (_screen.MouseDragTracking && _mouseButtons != 0);
            if (motion)
            {
                // Button-down motion uses button 0 with the motion bit; bare motion uses 3.
                int button = _mouseButtons != 0 ? BitOperations.TrailingZeroCount(_mouseButtons) : 3;
                ReportMouse(button, point.Position, released: false, motion: true);
            }
            e.Handled = true;
            return;
        }

        if (_selecting && point.Properties.IsLeftButtonPressed)
        {
            // Dragging past the top or bottom scrolls.
            if (point.Position.Y < 0)
                ScrollView(1);
            else if (point.Position.Y > Bounds.Height)
                ScrollView(-1);
            ExtendSelection(point.Position);
            return;
        }

        UpdateHover(point.Position, e.KeyModifiers);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_thumbDragOffset is not null)
        {
            _thumbDragOffset = null;
            e.Pointer.Capture(null);
            InvalidateVisual();
            return;
        }

        if (_mouseButtons != 0)
        {
            int button = e.InitialPressMouseButton switch
            {
                MouseButton.Right => 2,
                MouseButton.Middle => 1,
                _ => 0,
            };
            _mouseButtons &= ~(1 << button);
            ReportMouse(button, e.GetPosition(this), released: true);
            if (_mouseButtons == 0)
                e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }

        if (_selecting)
        {
            _selecting = false;
            e.Pointer.Capture(null);
            SelectionFinished();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_pointerOverScrollBar && _hoveredLink is null)
            return;
        _pointerOverScrollBar = false;
        _hoveredLink = null;
        InvalidateVisual();
    }

    /// <summary>True while the remote side wants pointer events instead of local selection.</summary>
    private bool MouseTrackingActive()
    {
        lock (_lock)
            return _screen.MouseTracking && _screen.MouseSgrEncoding && _scrollOffset == 0;
    }

    /// <summary>Sends one SGR mouse report (CSI &lt; button ; column ; row M/m), 1-based cells.</summary>
    private void ReportMouse(int button, Point position, bool released, bool motion = false)
    {
        var (column, row) = CellAt(position);
        int code = button + (motion ? 32 : 0);
        DataToSend?.Invoke(this, Encoding.ASCII.GetBytes($"\x1b[<{code};{column + 1};{row + 1}{(released ? "m" : "M")}"));
    }

    /// <summary>The screen cell under a point, limited to the grid.</summary>
    private (int Column, int Row) CellAt(Point position)
    {
        double width = _font?.CellWidth ?? 8, height = _font?.CellHeight ?? 16;
        return (Math.Clamp((int)Math.Floor((position.X - Inset) / width), 0, TerminalCols - 1),
            Math.Clamp((int)Math.Floor((position.Y - Inset) / height), 0, TerminalRows - 1));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (IsFromFindBar(e))
            return;

        if (e.KeyModifiers == ZoomModifier)
        {
            if (e.Delta.Y != 0)
                Zoom(Math.Sign(e.Delta.Y));
            e.Handled = true;
            return;
        }

        int lines = (int)Math.Round(e.Delta.Y * WheelLines);
        if (lines == 0)
            return;

        bool alternate, applicationCursor;
        lock (_lock)
        {
            alternate = _screen.IsAlternateScreen;
            applicationCursor = _screen.ApplicationCursorKeys;
        }

        if (MouseTrackingActive() && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            // Wheel up is button 64, wheel down 65 (one report per line).
            for (int i = 0; i < Math.Abs(lines); i++)
                ReportMouse(lines > 0 ? 64 : 65, e.GetPosition(this), released: false);
        }
        else if (alternate)
        {
            // Full-screen programs have no scrollback; scroll them with cursor keys like xterm's alternateScroll.
            var key = TerminalKeyEncoder.Encode(lines > 0 ? Key.Up : Key.Down, KeyModifiers.None, applicationCursor)!;
            DataToSend?.Invoke(this, Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(key, Math.Abs(lines)))));
        }
        else
        {
            ScrollView(lines);
        }
        e.Handled = true;
    }

    // ── Scrolling ──────────────────────────────────────────────────────────

    /// <summary>Scrolls by lines, up when positive.</summary>
    private void ScrollView(int lines)
    {
        lock (_lock)
        {
            if (_screen.IsAlternateScreen)
                return;
            _scrollOffset = (int)Math.Clamp((long)_scrollOffset + lines, 0, _screen.Scrollback.Count);
        }
        InvalidateVisual();
    }

    private bool IsOverScrollBar(Point position)
    {
        lock (_lock)
            return !_screen.IsAlternateScreen && _screen.Scrollback.Count > 0 && position.X >= Bounds.Width - ScrollBarHitWidth;
    }

    /// <summary>The scroll bar's thumb; call under the lock.</summary>
    private Rect ThumbRect()
    {
        double total = _screen.Scrollback.Count + _screen.Rows;
        double height = Math.Max(MinThumbHeight, Bounds.Height * _screen.Rows / total);
        double fraction = 1 - (double)_scrollOffset / _screen.Scrollback.Count;
        return new Rect(Bounds.Width - ScrollBarWidth - 2, 2 + fraction * (Bounds.Height - height - 4), ScrollBarWidth, height);
    }

    /// <summary>A slim bar over the text, visible while scrolled back or when the pointer is at the right edge.</summary>
    private void DrawScrollBar(DrawingContext context)
    {
        if (_screen.IsAlternateScreen || _screen.Scrollback.Count == 0
            || (_scrollOffset == 0 && !_pointerOverScrollBar && _thumbDragOffset is null))
        {
            return;
        }
        byte alpha = _pointerOverScrollBar || _thumbDragOffset is not null ? (byte)0x90 : (byte)0x50;
        context.DrawRectangle(BrushFor(_options.Scheme.Foreground, alpha), null, ThumbRect(), 3, 3);
    }

    private void BeginThumbDrag(double y)
    {
        lock (_lock)
        {
            var thumb = ThumbRect();
            // A click beside the thumb moves its middle there.
            _thumbDragOffset = y >= thumb.Y && y <= thumb.Bottom ? y - thumb.Y : thumb.Height / 2;
        }
        DragThumb(y);
    }

    private void DragThumb(double y)
    {
        lock (_lock)
        {
            if (_screen.Scrollback.Count == 0)
                return;
            double range = Bounds.Height - ThumbRect().Height - 4;
            double fraction = range <= 0 ? 1 : Math.Clamp((y - _thumbDragOffset!.Value - 2) / range, 0, 1);
            _scrollOffset = (int)Math.Round((1 - fraction) * _screen.Scrollback.Count);
        }
        InvalidateVisual();
    }

    // ── Links ──────────────────────────────────────────────────────────────

    private void UpdateHover(Point position, KeyModifiers modifiers)
    {
        bool overScrollBar = IsOverScrollBar(position);
        var link = modifiers.HasFlag(ZoomModifier) && !overScrollBar ? FindLink(position) : null;
        (long, int, int)? hovered = link is { } l ? (l.Line, l.Start, l.End) : null;
        Cursor = (link is not null ? HandCursor : overScrollBar ? ArrowCursor : IbeamCursor).Value;
        if (overScrollBar == _pointerOverScrollBar && hovered == _hoveredLink)
            return;
        _pointerOverScrollBar = overScrollBar;
        _hoveredLink = hovered;
        // The real target of a hyperlink is shown: its text can say anything.
        ToolTip.SetTip(this, link?.Uri);
        InvalidateVisual();
    }

    /// <summary>The link under a point: an OSC 8 hyperlink or an address in the text (also one that wraps).</summary>
    private (long Line, int Start, int End, string Uri)? FindLink(Point position)
    {
        lock (_lock)
        {
            var (column, row) = CellAt(position);
            long line = TopLine + row;
            if (LineAt(line) is not { } cells || column >= cells.Length)
                return null;

            if (cells[column].Link is not 0 and var id)
            {
                int start = column, end = column + 1;
                while (start > 0 && cells[start - 1].Link == id) start--;
                while (end < cells.Length && cells[end].Link == id) end++;
                return _screen.GetLink(id) is { } uri && TerminalLinks.IsOpenable(uri) ? (line, start, end, uri) : null;
            }

            var (first, last) = WrappedLines(line);
            var text = new StringBuilder();
            for (long l = first; l <= last; l++)
                AppendCells(text, LineAt(l)!);
            int offset = 0;
            for (long l = first; l < line; l++)
                offset += LineAt(l)!.Length;
            if (TerminalLinks.FindAt(text.ToString(), offset + column) is not { } found)
                return null;
            return (line, Math.Max(0, found.Start - offset), Math.Min(cells.Length, found.Start + found.Length - offset), found.Uri);
        }
    }

    /// <summary>One UTF-16 character per cell, so text positions are columns.</summary>
    private static void AppendCells(StringBuilder text, TerminalCell[] cells)
    {
        foreach (var cell in cells)
            text.Append(cell.IsSpacer || !cell.Rune.IsBmp ? '\uFFFC' : (char)cell.Rune.Value);
    }

    private void OpenLink(string uri)
    {
        if (TerminalLinks.IsOpenable(uri) && TopLevel.GetTopLevel(this) is { } topLevel)
            _ = topLevel.Launcher.LaunchUriAsync(new Uri(uri));
    }

    // ── Context menu ───────────────────────────────────────────────────────

    private void RightClick(Point position, KeyModifiers modifiers)
    {
        if (_options.RightClick == TerminalRightClick.CopyOrPaste && !modifiers.HasFlag(KeyModifiers.Control))
        {
            bool hasSelection;
            lock (_lock)
                hasSelection = HasSelection;
            if (!hasSelection)
            {
                _ = PasteAsync();
                return;
            }
            _ = CopySelectionAsync();
            lock (_lock)
                ClearSelection();
            InvalidateVisual();
            return;
        }
        CreateContextMenu(position).Open(this);
    }

    internal ContextMenu CreateContextMenu(Point position)
    {
        bool hasSelection, hasScrollback;
        lock (_lock)
        {
            hasSelection = HasSelection;
            hasScrollback = _screen.Scrollback.Count > 0;
        }

        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        void Add(string header, Action action, KeyGesture? gesture = null, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (FindLink(position) is { } link)
        {
            Add(Localizer.Get("TerminalOpenLink"), () => OpenLink(link.Uri));
            Add(Localizer.Get("TerminalCopyLink"), () => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(link.Uri));
            menu.Items.Add(new Separator());
        }
        Add(Localizer.Get("Copy"), () => _ = CopySelectionAsync(), new KeyGesture(Key.C, CopyModifiers), hasSelection);
        Add(Localizer.Get("Paste"), () => _ = PasteAsync(), new KeyGesture(Key.V, CopyModifiers));
        Add(Localizer.Get("TerminalSelectAll"), SelectAll, new KeyGesture(Key.A, CopyModifiers));
        menu.Items.Add(new Separator());
        Add(Localizer.Get("TerminalFind"), OpenFind, new KeyGesture(Key.F, CopyModifiers));
        Add(Localizer.Get("TerminalClearScrollback"), ClearScrollback, enabled: hasScrollback);
        Add(Localizer.Get("TerminalResetZoom"), () => Zoom(0), new KeyGesture(Key.D0, ZoomModifier), _zoom != 0);
        menu.Items.Add(new Separator());
        if (LogPath is { } path)
            Add(Localizer.Format("TerminalStopLogging", System.IO.Path.GetFileName(path)), () => LogTo(null));
        else
            Add(Localizer.Get("TerminalLogToFile"), () => _ = StartLoggingAsync());
        return menu;
    }

    private async Task StartLoggingAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.Get("TerminalLogToFile"),
            SuggestedFileName = $"session-{DateTime.Now:yyyyMMdd-HHmmss}.log",
            DefaultExtension = "log",
        });
        if (file?.TryGetLocalPath() is not { } path)
            return;
        try
        {
            LogTo(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Write($"\r\n\x1b[1;31m{ex.Message}\x1b[0m\r\n");
        }
    }

    // ── Input method ───────────────────────────────────────────────────────

    private sealed class TerminalTextInputClient(TerminalView view) : TextInputMethodClient
    {
        public override Visual TextViewVisual => view;
        public override bool SupportsPreedit => false;
        public override bool SupportsSurroundingText => false;
        public override string SurroundingText => string.Empty;
        public override TextSelection Selection { get; set; }

        public override Rect CursorRectangle
        {
            get
            {
                if (view._font is not { } font)
                    return default;
                lock (view._lock)
                    return view.CursorRect(font, view._screen.CursorColumn, 1);
            }
        }
    }
}
