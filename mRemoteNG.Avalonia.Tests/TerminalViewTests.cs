using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using mRemoteNG.Avalonia.Services;
using mRemoteNG.Core.Settings;
using mRemoteNG.Protocols.Ssh;
using mRemoteNG.Protocols.Ssh.Terminal;
using Xunit;
using static mRemoteNG.Avalonia.Tests.SessionTestSupport;

namespace mRemoteNG.Avalonia.Tests;

/// <summary>The terminal control: selection, copy, find, zoom, paste confirmation and settings.</summary>
public class TerminalViewTests
{
    private static (Window Window, TerminalView View) Show()
    {
        _ = TestHost.MainWindow;
        var view = new TerminalView();
        var window = new Window { Width = 600, Height = 300, Content = view };
        window.Show();
        Pump();
        view.Focus();
        Pump();
        return (window, view);
    }

    private static Point CellCenter(TerminalView view, int column, int row)
    {
        var cellWidth = (view.Bounds.Width - 2 * TerminalView.Inset) / view.TerminalCols;
        var cellHeight = (view.Bounds.Height - 2 * TerminalView.Inset) / view.TerminalRows;
        return new Point(TerminalView.Inset + (column + 0.5) * cellWidth, TerminalView.Inset + (row + 0.3) * cellHeight);
    }

    [AvaloniaFact]
    public void DoubleClick_SelectsAWord_TripleClickTheLine()
    {
        var (window, view) = Show();
        try
        {
            view.Write("one two-three four\r\nsecond");
            Pump();
            var point = CellCenter(view, 5, 0);

            for (var i = 0; i < 2; i++)
            {
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            Pump();
            view.SelectedText.Should().Contain("two").And.NotContain("one");

            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump();
            view.SelectedText.TrimEnd().Should().Be("one two-three four");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SelectAll_JoinsWrappedLines_AndIncludesTheScrollback()
    {
        var (window, view) = Show();
        try
        {
            var longLine = new string('x', view.TerminalCols + 5);
            view.Write("first\r\n" + longLine + "\r\n" + string.Concat(Enumerable.Range(0, 60).Select(i => $"line {i}\r\n")));
            Pump();

            view.SelectAll();

            var lines = view.SelectedText.ReplaceLineEndings("\n").Split('\n');
            lines[0].Should().Be("first");
            lines[1].Should().Be(longLine, "a line the terminal wrapped is one line when copied");
            lines.Should().Contain("line 59");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Find_StartsAtTheNewestMatch_AndWrapsAround()
    {
        var (window, view) = Show();
        try
        {
            view.Write("alpha 1\r\nbeta\r\nALPHA 2\r\n" + string.Concat(Enumerable.Repeat("filler\r\n", 60)));
            Pump();
            view.GetScreenText().Should().NotContain("alpha");
            string Counter() => string.Join('|', view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

            view.OpenFind();
            Pump();
            window.KeyTextInput("alpha");
            Pump();
            Counter().Should().MatchRegex(@"2\s*/\s*2");

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Pump();
            Counter().Should().MatchRegex(@"1\s*/\s*2");

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Pump();
            Counter().Should().MatchRegex(@"2\s*/\s*2", "it wraps around");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Zoom_ChangesTheGrid_AndTellsTheRemoteSide()
    {
        var (window, view) = Show();
        try
        {
            var columns = view.TerminalCols;
            var reported = 0;
            view.TerminalResized += (_, e) => reported = e.Columns;

            view.Zoom(4);
            Pump();

            view.EffectiveFontSize.Should().BeGreaterThan(TerminalOptions.Current.FontSize);
            view.TerminalCols.Should().BeLessThan(columns);
            reported.Should().Be(view.TerminalCols);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MultiLinePaste_IsConfirmed_UnlessTheProgramBracketsIt()
    {
        var (window, view) = Show();
        var before = TerminalView.ConfirmPaste;
        var asked = 0;
        var sent = new List<byte>();
        view.DataToSend += (_, data) => sent.AddRange(data);
        TerminalView.ConfirmPaste = (_, _) =>
        {
            asked++;
            return Task.FromResult(false);
        };
        try
        {
            await view.PasteTextAsync("single line");
            asked.Should().Be(0);
            sent.Should().NotBeEmpty();

            sent.Clear();
            await view.PasteTextAsync("rm -rf x\nls\n");
            asked.Should().Be(1);
            sent.Should().BeEmpty("the user said no");

            view.Write("\x1b[?2004h");
            Pump();
            await view.PasteTextAsync("a\nb\n");
            asked.Should().Be(1, "a shell with bracketed paste does not run the lines");
            sent.Should().NotBeEmpty();
        }
        finally
        {
            TerminalView.ConfirmPaste = before;
            window.Close();
        }
    }

    [Fact]
    public void Settings_AreMappedToTheTerminal()
    {
        var settings = new AppSettings
        {
            TerminalFontSize = 16,
            TerminalScrollbackLines = 500,
            TerminalCursorShape = TerminalCursorShape.Bar,
            TerminalCopyOnSelect = true,
            TerminalAllowClipboardWrite = true,
        };

        var options = TerminalSettings.ToOptions(settings, darkTheme: false);

        options.Scheme.Should().BeSameAs(TerminalColorScheme.Light, "without a chosen scheme the terminal follows the theme");
        (options.FontSize, options.ScrollbackLines, options.CursorShape).Should().Be((16d, 500, TerminalCursorShape.Bar));
        (options.CopyOnSelect, options.AllowClipboardWrite).Should().Be((true, true));

        settings.TerminalColorScheme = TerminalColorScheme.Classic.Name;
        TerminalSettings.ToOptions(settings, darkTheme: false).Scheme.Should().BeSameAs(TerminalColorScheme.Classic);
    }

    [Fact]
    public void PastePreview_IsShort()
    {
        var preview = TerminalSettings.PastePreview(string.Join('\n', Enumerable.Repeat(new string('a', 500), 40)));

        preview.Split('\n').Should().HaveCount(9);
        preview.Length.Should().BeLessThan(1000);
    }
}
