using System.Text;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using mRemoteNG.Protocols.Ssh.Terminal;

namespace mRemoteNG.Protocols.Ssh;

/// <summary>Selecting and finding text. Everything that reads the screen runs under the lock.</summary>
public sealed partial class TerminalView
{
    /// <summary>Selections up to this many lines are watched for changes of their text.</summary>
    private const int MaxWatchedLines = 500;

    /// <summary>Characters besides letters and digits that a double click selects as part of a word (paths, URLs, options).</summary>
    private const string WordCharacters = "_-./~@%+:?&=#,\\";

    private enum SelectionUnit
    {
        Cell,
        Word,
        Line,
    }

    /// <summary>A position between cells: before column <see cref="Column"/> of a line.</summary>
    private readonly record struct TextPosition(long Line, int Column) : IComparable<TextPosition>
    {
        public int CompareTo(TextPosition other) =>
            Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
    }

    private (TextPosition Start, TextPosition End)? _selection;
    private (TextPosition Start, TextPosition End) _selectionAnchor;
    private SelectionUnit _selectionUnit;
    private bool _selecting;
    private TerminalFindBar? _findBar;
    private string _findText = string.Empty;
    private (long Line, int Column)? _currentMatch;

    private bool HasSelection => _selection is { } s && s.Start.CompareTo(s.End) < 0;

    // ── Selection ──────────────────────────────────────────────────────────

    public void SelectAll()
    {
        lock (_lock)
        {
            long last = _screen.FirstScreenLine + _screen.Rows - 1;
            // Not the empty rows below the last output.
            while (last > _screen.FirstScreenLine && TerminalScreen.RowToString(LineAt(last)!).Length == 0)
                last--;
            long first = _screen.IsAlternateScreen ? _screen.FirstScreenLine : _screen.Scrollback.Dropped;
            _selection = (new TextPosition(first, 0), new TextPosition(last, _screen.Columns));
        }
        SelectionFinished();
        InvalidateVisual();
    }

    /// <summary>The selected text, empty for none.</summary>
    internal string SelectedText
    {
        get { lock (_lock) return GetSelectedText(); }
    }

    private void ClearSelection()
    {
        _selection = null;
        _selecting = false;
    }

    private void BeginSelection(Point position, int clicks, bool extend)
    {
        lock (_lock)
        {
            if (extend && _selection is not null)
            {
                _selecting = true;
                ExtendSelectionTo(position);
            }
            else
            {
                _selectionUnit = ((clicks - 1) % 3) switch
                {
                    1 => SelectionUnit.Word,
                    2 => SelectionUnit.Line,
                    _ => SelectionUnit.Cell,
                };
                _selectionAnchor = UnitAt(position);
                _selection = _selectionAnchor;
                _selecting = true;
            }
        }
        InvalidateVisual();
    }

    private void ExtendSelection(Point position)
    {
        lock (_lock)
            ExtendSelectionTo(position);
        InvalidateVisual();
    }

    private void ExtendSelectionTo(Point position)
    {
        var (start, end) = UnitAt(position);
        _selection = start.CompareTo(_selectionAnchor.Start) < 0
            ? (start, _selectionAnchor.End)
            : (_selectionAnchor.Start, end.CompareTo(_selectionAnchor.End) > 0 ? end : _selectionAnchor.End);
    }

    /// <summary>The cell boundary, word or (wrapped) line under a point.</summary>
    private (TextPosition Start, TextPosition End) UnitAt(Point position)
    {
        var (column, row) = CellAt(position);
        long line = TopLine + row;
        switch (_selectionUnit)
        {
            case SelectionUnit.Word:
                return WordAt(line, column);
            case SelectionUnit.Line:
                var (first, last) = WrappedLines(line);
                return (new TextPosition(first, 0), new TextPosition(last, _screen.Columns));
            default:
                int boundary = Math.Clamp((int)Math.Round((position.X - Inset) / (_font?.CellWidth ?? 8)), 0, _screen.Columns);
                var at = new TextPosition(line, boundary);
                return (at, at);
        }
    }

    private (TextPosition Start, TextPosition End) WordAt(long line, int column)
    {
        var start = new TextPosition(line, column);
        var end = new TextPosition(line, column + 1);
        if (!IsWordCell(line, column))
            return (start, end);

        while (Previous(start) is { } before && IsWordCell(before.Line, before.Column))
            start = before;
        while (Next(end) is { } after && IsWordCell(after.Line, after.Column))
            end = after with { Column = after.Column + 1 };
        return (start, end);

        // Words continue over a wrapped line end.
        TextPosition? Previous(TextPosition p) => p.Column > 0
            ? p with { Column = p.Column - 1 }
            : LineAt(p.Line - 1) is { } above && above[^1].Wrapped ? new TextPosition(p.Line - 1, above.Length - 1) : null;

        TextPosition? Next(TextPosition p) => LineAt(p.Line) is not { } cells ? null
            : p.Column < cells.Length ? p
            : cells[^1].Wrapped && LineAt(p.Line + 1) is not null ? new TextPosition(p.Line + 1, 0) : null;
    }

    private bool IsWordCell(long line, int column)
    {
        if (LineAt(line) is not { } cells || column >= cells.Length)
            return false;
        var cell = cells[column];
        return cell.IsSpacer || Rune.IsLetterOrDigit(cell.Rune) || (cell.Rune.IsAscii && WordCharacters.Contains((char)cell.Rune.Value));
    }

    /// <summary>The first and last screen line of the text line that <paramref name="line"/> is part of.</summary>
    private (long First, long Last) WrappedLines(long line)
    {
        long first = line, last = line;
        while (LineAt(first - 1) is { Length: > 0 } above && above[^1].Wrapped)
            first--;
        while (LineAt(last) is { Length: > 0 } cells && cells[^1].Wrapped && LineAt(last + 1) is not null)
            last++;
        return (first, last);
    }

    /// <summary>The selected columns of a line as [start, end).</summary>
    private (int Start, int End) SelectedColumns(long line, int count)
    {
        if (!HasSelection)
            return (0, 0);
        var (start, end) = _selection!.Value;
        if (line < start.Line || line > end.Line)
            return (0, 0);
        return (line == start.Line ? Math.Min(start.Column, count) : 0, line == end.Line ? Math.Min(end.Column, count) : count);
    }

    /// <summary>The selected text; lines the terminal wrapped are joined again.</summary>
    private string GetSelectedText()
    {
        if (!HasSelection)
            return string.Empty;
        var (start, end) = _selection!.Value;
        var text = new StringBuilder();
        for (long line = start.Line; line <= end.Line; line++)
        {
            if (LineAt(line) is not { } cells)
                continue;
            var (from, to) = SelectedColumns(line, cells.Length);
            bool continues = line < end.Line && cells[^1].Wrapped;
            if (continues)
            {
                foreach (var cell in cells.AsSpan(from..to))
                {
                    if (!cell.IsSpacer)
                        text.Append(cell.Rune.ToString());
                }
            }
            else
            {
                text.Append(TerminalScreen.RowToString(cells[from..to]));
                if (line < end.Line)
                    text.Append(Environment.NewLine);
            }
        }
        return text.ToString();
    }

    /// <summary>The selected text while it is small enough to compare after every write, otherwise null.</summary>
    private string? SelectionSnapshot() =>
        HasSelection && _selection!.Value.End.Line - _selection.Value.Start.Line < MaxWatchedLines
        && _selection.Value.End.Line >= _screen.FirstScreenLine
            ? GetSelectedText()
            : null;

    // ── Find ───────────────────────────────────────────────────────────────

    /// <summary>Opens the find bar, with a one-line selection as the text to look for.</summary>
    public void OpenFind()
    {
        _findBar ??= new TerminalFindBar(this);
        Content = _findBar;
        var selected = SelectedText;
        if (selected.Length > 0 && !selected.Contains('\n'))
            _findBar.Query = selected;
        _findBar.FocusQuery();
        SetFindText(_findBar.Query);
    }

    internal void CloseFind()
    {
        Content = null;
        _findText = string.Empty;
        _currentMatch = null;
        Focus();
        InvalidateVisual();
    }

    internal void SetFindText(string text)
    {
        _findText = text;
        _currentMatch = null;
        FindNext(backwards: true);
    }

    /// <summary>Goes to the next match, wrapping around, and scrolls it into view.</summary>
    internal void FindNext(bool backwards)
    {
        int index = 0, count = 0;
        lock (_lock)
        {
            var matches = _findText.Length == 0 ? [] : FindAll();
            count = matches.Count;
            if (count > 0)
            {
                if (_currentMatch is not { } current)
                    index = backwards ? count - 1 : 0;
                else if (backwards)
                    index = matches.FindLastIndex(m => m.CompareTo(current) < 0) is >= 0 and var before ? before : count - 1;
                else
                    index = matches.FindIndex(m => m.CompareTo(current) > 0) is >= 0 and var after ? after : 0;

                _currentMatch = matches[index];
                long line = matches[index].Item1, top = TopLine;
                if (line < top || line >= top + _screen.Rows)
                    _scrollOffset = (int)Math.Clamp(_screen.FirstScreenLine - line + _screen.Rows / 2, 0, _screen.Scrollback.Count);
            }
        }
        _findBar?.ShowResult(count == 0 ? 0 : index + 1, count);
        InvalidateVisual();
    }

    private List<(long Line, int Column)> FindAll()
    {
        var matches = new List<(long, int)>();
        long first = _screen.IsAlternateScreen ? _screen.FirstScreenLine : _screen.Scrollback.Dropped;
        var text = new StringBuilder();
        for (long line = first; line < _screen.FirstScreenLine + _screen.Rows; line++)
        {
            foreach (int column in MatchesIn(LineAt(line)!, text))
                matches.Add((line, column));
        }
        return matches;
    }

    private IEnumerable<int> MatchesIn(TerminalCell[] cells, StringBuilder buffer)
    {
        buffer.Clear();
        AppendCells(buffer, cells);
        var text = buffer.ToString();
        for (int i = text.IndexOf(_findText, StringComparison.OrdinalIgnoreCase); i >= 0;
             i = text.IndexOf(_findText, i + _findText.Length, StringComparison.OrdinalIgnoreCase))
        {
            yield return i;
        }
    }

    private void DrawMatches(DrawingContext context, TerminalFont font, TerminalCell[] row, int count, long line, double top)
    {
        if (_findText.Length == 0)
            return;
        foreach (int column in MatchesIn(row, _glyphText))
        {
            bool current = _currentMatch == (line, column);
            FillCells(context, font, Math.Min(column, count), Math.Min(column + _findText.Length, count), top,
                BrushFor(0xF0A020, current ? (byte)0xB0 : (byte)0x50));
        }
        _glyphText.Clear();
    }

    private bool IsFromFindBar(RoutedEventArgs e) =>
        _findBar is not null && e.Source is Visual source && (ReferenceEquals(source, _findBar) || _findBar.IsVisualAncestorOf(source));
}
