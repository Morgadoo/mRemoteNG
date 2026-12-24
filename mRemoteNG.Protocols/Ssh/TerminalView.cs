using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using mRemoteNG.Protocols.Ssh.Terminal;
using mRemoteNG.Core.Settings;

namespace mRemoteNG.Protocols.Ssh;

/// <summary>Terminal size in character cells and pixels.</summary>
public sealed class TerminalSizeEventArgs(int columns, int rows, int pixelWidth, int pixelHeight) : EventArgs
{
    public int Columns { get; } = columns;
    public int Rows { get; } = rows;
    public int PixelWidth { get; } = pixelWidth;
    public int PixelHeight { get; } = pixelHeight;
}

/// <summary>
/// xterm-compatible terminal control used for SSH, Telnet, rlogin, serial and local shells.
/// Escape sequences are interpreted by <see cref="TerminalScreen"/>; this control renders the
/// screen, turns keyboard/clipboard input into bytes (<see cref="DataToSend"/>) and reports size
/// changes (<see cref="TerminalResized"/>) so the remote side can be told the window size.
/// Fonts, colours and behaviour come from <see cref="TerminalOptions.Current"/>.
///
/// Mouse: drag, double-click (word) or triple-click (line) to select, Shift+click to extend, Ctrl+click opens a
/// link, the wheel scrolls the scrollback (or sends cursor keys on the alternate screen), Ctrl+wheel zooms.
/// When the remote side enables mouse tracking (DECSET 1000/1002/1003), pointer events are reported back in the
/// SGR encoding instead, so full-screen TUIs receive clicks, drags and wheel input; hold Shift to select anyway.
/// Keyboard: Ctrl+Shift+C/V copy and paste, Ctrl+Shift+F finds, Ctrl+Shift+A selects everything, Ctrl+plus/minus/0
/// zoom, Shift+PageUp/PageDown scroll. On macOS the same with Cmd (Cmd+C/V/F/A/plus/minus/0).
/// </summary>
/// <remarks>
/// Output may arrive on any thread and in bursts: <see cref="Write"/> only updates the model and queues one repaint,
/// so an idle terminal costs nothing and a busy one is drawn at most once per frame. Lines are addressed by their
/// permanent number (see <see cref="TerminalScreen.FirstScreenLine"/>), which keeps a selection on its text while
/// new output scrolls the screen.
/// </remarks>
public sealed partial class TerminalView : UserControl
{
    /// <summary>Space between the edge of the control and the text.</summary>
    internal const double Inset = 6;

    private static readonly TimeSpan SynchronizedOutputTimeout = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan BellDuration = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan BlinkInterval = TimeSpan.FromMilliseconds(530);

    private readonly TerminalScreen _screen = new(80, 24, TerminalOptions.Current.ScrollbackLines);
    private readonly object _lock = new();
    private readonly Dictionary<uint, IBrush> _brushes = [];
    private readonly List<GlyphInfo> _glyphRun = [];
    private readonly StringBuilder _glyphText = new();
    private readonly DispatcherTimer _blinkTimer;

    private TerminalOptions _options = TerminalOptions.Current;
    private TerminalFont? _font;
    private double _zoom;
    private int _repaintQueued;
    private int _synchronizedRepaintQueued;
    private int _scrollOffset;
    private bool _cursorBlinkOff;
    private bool _bellActive;
    private TerminalSessionLog? _log;

    public TerminalView()
    {
        // No Background: UserControl's template paints it above Render(), hiding the terminal.
        // Render() fills the background itself.
        Focusable = true;
        ClipToBounds = true;

        _screen.Response += reply => DataToSend?.Invoke(this, Encoding.UTF8.GetBytes(reply));
        _screen.Bell += OnBell;
        _screen.ClipboardWrite += OnClipboardWrite;
        _screen.DefaultColors = (_options.Scheme.Foreground, _options.Scheme.Background);

        _blinkTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = BlinkInterval };
        _blinkTimer.Tick += (_, _) =>
        {
            _cursorBlinkOff = !_cursorBlinkOff;
            InvalidateVisual();
        };

        InitializeInput();
    }

    // ── Public API ─────────────────────────────────────────────────────────

    private const double FallbackCellWidth = 8.4;
    private const double FallbackCellHeight = 16;

    public int TerminalCols { get; private set; } = 80;
    public int TerminalRows { get; private set; } = 24;

    /// <summary>Bytes to send to the remote side (keystrokes, pastes, terminal replies).</summary>
    public event EventHandler<byte[]>? DataToSend;

    /// <summary>Raised on the UI thread when the terminal's size in cells changes.</summary>
    public event EventHandler<TerminalSizeEventArgs>? TerminalResized;

    /// <summary>Window title set by the remote side (OSC 0/2).</summary>
    public string Title
    {
        get { lock (_lock) return _screen.Title; }
    }

    /// <summary>The font size in use: the option plus this terminal's zoom.</summary>
    public double EffectiveFontSize =>
        Math.Clamp(_options.FontSize + _zoom, TerminalOptions.MinFontSize, TerminalOptions.MaxFontSize);

    /// <summary>The file this terminal's output is written to, or null.</summary>
    public string? LogPath
    {
        get { lock (_lock) return _log?.Path; }
    }

    /// <summary>Feeds decoded output from the remote side. Thread-safe.</summary>
    public void Write(string text)
    {
        bool waitForMore;
        lock (_lock)
        {
            long firstLine = _screen.FirstScreenLine;
            bool alternate = _screen.IsAlternateScreen;
            var selected = SelectionSnapshot();

            _screen.Feed(text);

            // Reading the scrollback stays where it is while new lines arrive below.
            if (_scrollOffset > 0)
                _scrollOffset = (int)Math.Min(_scrollOffset + _screen.FirstScreenLine - firstLine, _screen.Scrollback.Count);
            if (alternate != _screen.IsAlternateScreen)
            {
                _scrollOffset = 0;
                ClearSelection();
            }
            else if (selected is not null && selected != SelectionSnapshot())
            {
                ClearSelection(); // the selected text itself was overwritten
            }
            waitForMore = _screen.SynchronizedOutput;
            WriteLog(text);
        }

        if (!waitForMore)
        {
            QueueRepaint();
        }
        else if (Interlocked.Exchange(ref _synchronizedRepaintQueued, 1) == 0)
        {
            // The program shows the finished frame itself; this is for one that never does.
            Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(() =>
            {
                Volatile.Write(ref _synchronizedRepaintQueued, 0);
                InvalidateVisual();
            }, SynchronizedOutputTimeout));
        }
    }

    /// <summary>Starts writing the output to <paramref name="path"/> as plain text (appending), or stops with null.</summary>
    public void LogTo(string? path)
    {
        var log = path is null ? null : new TerminalSessionLog(path);
        lock (_lock)
        {
            _log?.Dispose();
            _log = log;
        }
    }

    /// <summary>Empties the scrollback; the screen itself stays.</summary>
    public void ClearScrollback()
    {
        lock (_lock)
        {
            _screen.Scrollback.Clear();
            _scrollOffset = 0;
            ClearSelection();
        }
        InvalidateVisual();
    }

    /// <summary>Changes this terminal's font size by <paramref name="steps"/> points; 0 returns to the option.</summary>
    public void Zoom(int steps)
    {
        double wanted = steps == 0 ? _options.FontSize : EffectiveFontSize + steps;
        _zoom = Math.Clamp(wanted, TerminalOptions.MinFontSize, TerminalOptions.MaxFontSize) - _options.FontSize;
        UpdateFont();
    }

    /// <summary>Current screen contents as text (diagnostics and tests).</summary>
    internal string GetScreenText()
    {
        lock (_lock)
            return _screen.GetScreenText();
    }

    private void WriteLog(string text)
    {
        try
        {
            _log?.Write(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A full disk must not take the session down; the log ends here.
            System.Diagnostics.Trace.TraceError($"Terminal log {_log?.Path} stopped: {ex.Message}");
            _log = null;
        }
    }

    // ── Lifetime and options ───────────────────────────────────────────────

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Cursor ??= IbeamCursor.Value;
        TerminalOptions.CurrentChanged += OnOptionsChanged;
        if (TopLevel.GetTopLevel(this) is { } topLevel)
            topLevel.ScalingChanged += OnScalingChanged;
        ApplyOptions();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        TerminalOptions.CurrentChanged -= OnOptionsChanged;
        if (e.Root is TopLevel topLevel)
            topLevel.ScalingChanged -= OnScalingChanged;
        _blinkTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScalingChanged(object? sender, EventArgs e) => UpdateFont();

    private void OnOptionsChanged() => Dispatcher.UIThread.Post(ApplyOptions);

    private void ApplyOptions()
    {
        _options = TerminalOptions.Current;
        lock (_lock)
        {
            _screen.DefaultColors = (_options.Scheme.Foreground, _options.Scheme.Background);
            _screen.ScrollbackLimit = _options.ScrollbackLines;
            _scrollOffset = Math.Min(_scrollOffset, _screen.Scrollback.Count);
        }
        RestartBlink();
        UpdateFont();
    }

    private void UpdateFont()
    {
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        _font = new TerminalFont(_options.FontFamily, EffectiveFontSize, scaling);
        UpdateTerminalSize();
        InvalidateVisual();
    }

    private void QueueRepaint()
    {
        if (Interlocked.Exchange(ref _repaintQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Volatile.Write(ref _repaintQueued, 0);
                InvalidateVisual();
            }, DispatcherPriority.Render);
        }
    }

    private void RestartBlink()
    {
        _cursorBlinkOff = false;
        _blinkTimer.Stop();
        bool? requested;
        lock (_lock)
            requested = _screen.CursorBlink;
        if ((requested ?? _options.CursorBlink) && IsFocused)
            _blinkTimer.Start();
    }

    /// <summary>Raised under the lock, on the thread that feeds the terminal.</summary>
    private void OnBell()
    {
        if (!_options.VisualBell || _bellActive)
            return;
        _bellActive = true;
        Dispatcher.UIThread.Post(() =>
        {
            InvalidateVisual();
            DispatcherTimer.RunOnce(() =>
            {
                _bellActive = false;
                InvalidateVisual();
            }, BellDuration);
        });
    }

    private void OnClipboardWrite(string text)
    {
        if (_options.AllowClipboardWrite)
            Dispatcher.UIThread.Post(() => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text));
    }

    // ── Rendering ──────────────────────────────────────────────────────────

    /// <summary>The permanent number of the first line shown.</summary>
    private long TopLine => _screen.FirstScreenLine - _scrollOffset;

    /// <summary>The cells of a line by its permanent number, or null when it is gone or not there yet.</summary>
    private TerminalCell[]? LineAt(long line)
    {
        long index = line - _screen.Scrollback.Dropped;
        if (index < 0)
            return null;
        if (index < _screen.Scrollback.Count)
            return _screen.Scrollback[(int)index];
        index -= _screen.Scrollback.Count;
        return index < _screen.Rows ? _screen.GetRow((int)index) : null;
    }

    public override void Render(DrawingContext context)
    {
        var scheme = _options.Scheme;
        context.FillRectangle(BrushFor(scheme.Background), new Rect(Bounds.Size));
        if (_font is not { } font)
            return;

        lock (_lock)
        {
            _scrollOffset = Math.Min(_scrollOffset, _screen.Scrollback.Count);
            long top = TopLine;
            for (int y = 0; y < _screen.Rows; y++)
            {
                if (LineAt(top + y) is { } row)
                    DrawRow(context, font, row, y, top + y);
            }

            if (_scrollOffset == 0 && _screen.CursorVisible)
                DrawCursor(context, font);
            DrawScrollBar(context);
        }

        if (_bellActive)
            context.FillRectangle(BrushFor(scheme.Foreground, 0x24), new Rect(Bounds.Size));
    }

    private void DrawRow(DrawingContext context, TerminalFont font, TerminalCell[] row, int y, long line)
    {
        var scheme = _options.Scheme;
        double top = Inset + y * font.CellHeight;
        int count = Math.Min(row.Length, _screen.Columns);
        var (selectionStart, selectionEnd) = SelectedColumns(line, count);

        for (int start = 0; start < count;)
        {
            uint background = scheme.ResolveCell(row[start].Attributes).Background;
            int end = start + 1;
            while (end < count && scheme.ResolveCell(row[end].Attributes).Background == background)
                end++;
            if (background != scheme.Background)
                FillCells(context, font, start, end, top, BrushFor(background));
            start = end;
        }
        DrawMatches(context, font, row, count, line, top);
        if (selectionEnd > selectionStart)
            FillCells(context, font, selectionStart, selectionEnd, top, BrushFor(scheme.Selection));

        for (int start = 0; start < count;)
        {
            var attributes = row[start].Attributes;
            ushort link = row[start].Link;
            int end = start + 1;
            while (end < count && row[end].Attributes == attributes && row[end].Link == link)
                end++;

            var brush = BrushFor(scheme.ResolveCell(attributes).Foreground, attributes.Has(TerminalStyle.Dim) ? (byte)0x99 : (byte)0xFF);
            DrawGlyphs(context, font, row, start, end, top, TerminalFont.StyleIndex(attributes), brush);

            if (attributes.Has(TerminalStyle.Underline) || link != 0)
                FillLine(context, font, start, end, top + font.Baseline + 2 * font.Pixel, brush);
            if (attributes.Has(TerminalStyle.Strikethrough))
                FillLine(context, font, start, end, top + Math.Round(font.CellHeight / 2), brush);
            start = end;
        }

        if (_hoveredLink is { } hovered && hovered.Line == line)
            FillLine(context, font, hovered.Start, Math.Min(count, hovered.End), top + font.Baseline + 2 * font.Pixel, BrushFor(scheme.Foreground));
    }

    /// <summary>
    /// Draws cells as glyph runs with every glyph placed on the cell grid. Runs are split only where the font
    /// changes (fallback fonts) or a block element is drawn as a shape.
    /// </summary>
    private void DrawGlyphs(DrawingContext context, TerminalFont font, TerminalCell[] row, int start, int end, double top, int style, IBrush brush)
    {
        if (!font.IsUsable)
            return;

        IGlyphTypeface? typeface = null;
        int runStart = start;
        for (int x = start; x < end; x++)
        {
            var cell = row[x];
            if (cell.IsSpacer)
                continue;
            int codePoint = cell.Rune.Value;

            if (codePoint == ' ' || codePoint == 0 || BlockGlyphs.Handles(codePoint))
            {
                // Spaces inside a run only widen the glyph before them; anything else ends the run.
                if (codePoint is ' ' or 0)
                {
                    if (typeface is not null)
                        Widen(font.CellWidth);
                    continue;
                }
                Flush();
                BlockGlyphs.Draw(context, codePoint, new Rect(Inset + x * font.CellWidth, top, font.CellWidth, font.CellHeight), brush, font.Pixel);
                continue;
            }

            if (!font.TryGetGlyph(codePoint, style, out var glyphTypeface, out ushort glyph))
                continue;
            if (!ReferenceEquals(glyphTypeface, typeface))
            {
                Flush();
                typeface = glyphTypeface;
                runStart = x;
            }
            _glyphRun.Add(new GlyphInfo(glyph, _glyphText.Length, cell.Width * font.CellWidth));
            _glyphText.Append(cell.Rune.ToString());
        }
        Flush();

        void Widen(double width)
        {
            var last = _glyphRun[^1];
            _glyphRun[^1] = new GlyphInfo(last.GlyphIndex, last.GlyphCluster, last.GlyphAdvance + width, last.GlyphOffset);
        }

        void Flush()
        {
            if (typeface is not null && _glyphRun.Count > 0)
            {
                using var run = new GlyphRun(typeface, font.Size, _glyphText.ToString().AsMemory(), _glyphRun.ToArray(),
                    new Point(Inset + runStart * font.CellWidth, top + font.Baseline));
                context.DrawGlyphRun(brush, run);
            }
            typeface = null;
            _glyphRun.Clear();
            _glyphText.Clear();
        }
    }

    private static void FillCells(DrawingContext context, TerminalFont font, int start, int end, double top, IBrush brush) =>
        context.FillRectangle(brush, new Rect(Inset + start * font.CellWidth, top, (end - start) * font.CellWidth, font.CellHeight));

    private static void FillLine(DrawingContext context, TerminalFont font, int start, int end, double y, IBrush brush)
    {
        if (end > start)
            context.FillRectangle(brush, new Rect(Inset + start * font.CellWidth, y, (end - start) * font.CellWidth, font.Pixel));
    }

    private void DrawCursor(DrawingContext context, TerminalFont font)
    {
        if (_cursorBlinkOff && IsFocused)
            return;
        int column = Math.Min(_screen.CursorColumn, _screen.Columns - 1);
        var cell = _screen.GetCell(_screen.CursorRow, column);
        var rect = CursorRect(font, column, cell.IsWide ? 2 : 1);
        var brush = BrushFor(_options.Scheme.Cursor);

        if (!IsFocused)
        {
            context.DrawRectangle(new Pen(brush, font.Pixel), rect.Deflate(font.Pixel / 2));
            return;
        }

        switch (_screen.CursorShape ?? _options.CursorShape)
        {
            case TerminalCursorShape.Underline:
                context.FillRectangle(brush, new Rect(rect.X, rect.Bottom - 2, rect.Width, 2));
                break;
            case TerminalCursorShape.Bar:
                context.FillRectangle(brush, new Rect(rect.X, rect.Y, 2, rect.Height));
                break;
            default:
                context.FillRectangle(brush, rect);
                // The character under the block stays readable: it is drawn again in the background colour.
                DrawGlyphs(context, font, _screen.GetRow(_screen.CursorRow), column, column + 1, rect.Y,
                    TerminalFont.StyleIndex(cell.Attributes), BrushFor(_options.Scheme.Background));
                break;
        }
    }

    private Rect CursorRect(TerminalFont font, int column, int span) =>
        new(Inset + column * font.CellWidth, Inset + _screen.CursorRow * font.CellHeight, span * font.CellWidth, font.CellHeight);

    private IBrush BrushFor(uint rgb, byte alpha = 0xFF)
    {
        uint key = ((uint)alpha << 24) | rgb;
        if (!_brushes.TryGetValue(key, out var brush))
        {
            // Truecolour gradients produce endless colours; start over rather than keep them all.
            if (_brushes.Count > 4096)
                _brushes.Clear();
            brush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromUInt32(key));
            _brushes[key] = brush;
        }
        return brush;
    }

    // ── Size ───────────────────────────────────────────────────────────────

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateTerminalSize();
    }

    private void UpdateTerminalSize()
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        // Laid out before the font is measured (not attached yet): estimate; attaching corrects it.
        double cellWidth = _font?.CellWidth ?? FallbackCellWidth, cellHeight = _font?.CellHeight ?? FallbackCellHeight;

        // Floor: only report rows/columns that are fully visible, otherwise a TUI paints into a
        // region the view clips and its top rows become unreachable.
        int cols = Math.Max(10, (int)Math.Floor((Bounds.Width - 2 * Inset) / cellWidth));
        int rows = Math.Max(4, (int)Math.Floor((Bounds.Height - 2 * Inset) / cellHeight));
        if (cols == TerminalCols && rows == TerminalRows)
            return;

        lock (_lock)
        {
            _screen.Resize(cols, rows);
            ClearSelection();
        }
        TerminalCols = cols;
        TerminalRows = rows;
        TerminalResized?.Invoke(this, new TerminalSizeEventArgs(
            cols, rows, (int)Math.Round(cols * cellWidth), (int)Math.Round(rows * cellHeight)));
        InvalidateVisual();
    }
}
