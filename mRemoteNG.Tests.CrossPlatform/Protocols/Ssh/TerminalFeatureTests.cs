using System.Text;
using FluentAssertions;
using mRemoteNG.Core.Settings;
using mRemoteNG.Protocols.Ssh.Terminal;
using Xunit;

namespace mRemoteNG.Tests.CrossPlatform.Protocols.Ssh;

/// <summary>Links, clipboard, colour queries, cursor styles and the other sequences beyond plain VT100.</summary>
public sealed class TerminalFeatureTests
{
    private const string Esc = "\x1b";
    private const string Bel = "\a";

    private static TerminalScreen Screen(int cols = 20, int rows = 4) => new(cols, rows, scrollbackLimit: 100);

    private static List<string> Responses(TerminalScreen screen, string input)
    {
        var responses = new List<string>();
        screen.Response += responses.Add;
        screen.Feed(input);
        return responses;
    }

    // ── Links ──────────────────────────────────────────────────────────────

    [Fact]
    public void Osc8_MarksTheCellsBetweenOpenAndClose()
    {
        var s = Screen();

        s.Feed($"a{Esc}]8;id=1;https://example.com/x{Bel}link{Esc}]8;;{Bel}b");

        s.GetLineText(0).Should().Be("alinkb");
        s.GetLink(s.GetCell(0, 0).Link).Should().BeNull();
        s.GetLink(s.GetCell(0, 1).Link).Should().Be("https://example.com/x");
        s.GetLink(s.GetCell(0, 4).Link).Should().Be("https://example.com/x");
        s.GetLink(s.GetCell(0, 5).Link).Should().BeNull();
    }

    [Theory]
    [InlineData("see https://example.com/a?b=1, ok", 10, "https://example.com/a?b=1")]
    [InlineData("(https://example.com/a_(b))", 5, "https://example.com/a_(b)")]
    [InlineData("see https://example.com now", 1, null)]
    [InlineData("no links here", 4, null)]
    public void PlainTextLinks_AreFoundWithoutTheSurroundingPunctuation(string text, int index, string? expected) =>
        TerminalLinks.FindAt(text, index)?.Uri.Should().Be(expected);

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("mailto:a@example.com", true)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("vbscript:x", false)]
    [InlineData(null, false)]
    public void OnlyWebAndMailLinks_CanBeOpened(string? uri, bool openable) =>
        TerminalLinks.IsOpenable(uri).Should().Be(openable, "remote output must not start local programs");

    // ── Clipboard (OSC 52) ─────────────────────────────────────────────────

    [Fact]
    public void Osc52_ReportsTextToCopy_AndNeverAnswersAClipboardRead()
    {
        var s = Screen();
        var written = new List<string>();
        s.ClipboardWrite += written.Add;

        var responses = Responses(s, $"{Esc}]52;c;{Convert.ToBase64String("héllo"u8)}{Bel}{Esc}]52;c;?{Bel}{Esc}]52;c;not base64!{Bel}");

        written.Should().Equal("héllo");
        responses.Should().BeEmpty("the server must not read the local clipboard");
    }

    // ── Queries ────────────────────────────────────────────────────────────

    [Fact]
    public void ColourQueries_AnswerWithTheDefaultColours()
    {
        var s = Screen();
        s.DefaultColors = (0x112233, 0xAABBCC);

        var responses = Responses(s, $"{Esc}]10;?{Bel}{Esc}]11;?{Bel}");

        responses.Should().HaveCount(2);
        responses[0].Should().Contain("10;rgb:1111/2222/3333");
        responses[1].Should().Contain("11;rgb:aaaa/bbbb/cccc");
    }

    [Fact]
    public void ModeQuery_TellsSetResetAndUnknown()
    {
        var responses = Responses(Screen(), $"{Esc}[?2004h{Esc}[?2004$p{Esc}[?1004$p{Esc}[?9999$p");

        responses.Should().Equal($"{Esc}[?2004;1$y", $"{Esc}[?1004;2$y", $"{Esc}[?9999;0$y");
    }

    // ── Cursor, modes ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(1, TerminalCursorShape.Block, true)]
    [InlineData(2, TerminalCursorShape.Block, false)]
    [InlineData(4, TerminalCursorShape.Underline, false)]
    [InlineData(5, TerminalCursorShape.Bar, true)]
    public void CursorStyle_FollowsTheProgram_AndZeroGivesItBackToTheUser(int style, TerminalCursorShape shape, bool blink)
    {
        var s = Screen();

        s.Feed($"{Esc}[{style} q");
        (s.CursorShape, s.CursorBlink).Should().Be((shape, blink));

        s.Feed($"{Esc}[0 q");
        s.CursorShape.Should().BeNull();
        s.CursorBlink.Should().BeNull();
    }

    [Fact]
    public void FocusReportingAndSynchronizedOutput_AreTracked()
    {
        var s = Screen();

        s.Feed($"{Esc}[?1004h{Esc}[?2026h");
        (s.FocusReporting, s.SynchronizedOutput).Should().Be((true, true));

        s.Feed($"{Esc}[?1004l{Esc}[?2026l");
        (s.FocusReporting, s.SynchronizedOutput).Should().Be((false, false));
    }

    // ── Text ───────────────────────────────────────────────────────────────

    [Fact]
    public void CombiningMark_JoinsTheCharacterBefore()
    {
        var s = Screen();

        s.Feed("e\u0301x");

        s.CursorColumn.Should().Be(2);
        s.GetLineText(0).Normalize(NormalizationForm.FormC).Should().Be("éx");
    }

    [Fact]
    public void WideCharacter_TakesTwoColumns_AndWrapsWhole()
    {
        var s = Screen(cols: 3);

        s.Feed("ab日");

        s.GetLineText(0).Should().Be("ab");
        s.GetLineText(1).Should().Be("日");
        s.GetCell(1, 0).IsWide.Should().BeTrue();
        s.GetCell(1, 1).IsSpacer.Should().BeTrue();
    }

    [Fact]
    public void Scrollback_IsCapped_AndLineNumbersStayStable()
    {
        var s = new TerminalScreen(10, 2, scrollbackLimit: 3);

        for (var i = 0; i < 20; i++)
            s.Feed($"{i}\r\n");

        s.Scrollback.Count.Should().Be(3);
        // 20 lines and the empty one the cursor is on; the screen shows the last two.
        s.FirstScreenLine.Should().Be(19);
        s.GetLineText(0).Should().Be("19");
        TerminalScreen.RowToString(s.Scrollback[^1]).Should().Be("18");
    }

    [Fact]
    public void AnyInputSplitAnywhere_GivesTheSameScreen()
    {
        var input = $"{Esc}[1;31mréd{Esc}[0m 日本 {Esc}]8;;https://example.com{Bel}l{Esc}]8;;{Bel}\r\n{Esc}[2;5Hx{Esc}[38;2;1;2;3my😀{Esc}[K";
        var whole = Screen();
        whole.Feed(input);

        for (var split = 1; split < input.Length; split++)
        {
            var parts = Screen();
            parts.Feed(input[..split]);
            parts.Feed(input[split..]);

            parts.GetScreenText().Should().Be(whole.GetScreenText(), "split at {0}", split);
            for (var column = 0; column < parts.Columns; column++)
                parts.GetCell(1, column).Should().Be(whole.GetCell(1, column), "split at {0}, column {1}", split, column);
        }
    }

    // ── Colour schemes ─────────────────────────────────────────────────────

    [Fact]
    public void Schemes_HaveUniqueNames_AndReadableText()
    {
        TerminalColorScheme.All.Select(s => s.Name).Should().OnlyHaveUniqueItems();
        foreach (var scheme in TerminalColorScheme.All)
        {
            Contrast(scheme.Foreground, scheme.Background).Should().BeGreaterThan(4, scheme.Name);
            TerminalColorScheme.Find(scheme.Name).Should().BeSameAs(scheme);
        }
        TerminalColorScheme.Find("no such scheme").Should().BeNull();
    }

    private static double Contrast(uint a, uint b)
    {
        static double Luminance(uint c)
        {
            static double Channel(uint v) => v / 255.0 <= 0.03928 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            return 0.2126 * Channel(c >> 16 & 0xFF) + 0.7152 * Channel(c >> 8 & 0xFF) + 0.0722 * Channel(c & 0xFF);
        }
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    // ── Session log ────────────────────────────────────────────────────────

    [Fact]
    public void SessionLog_KeepsTheText_WithoutEscapeSequences()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mrng-log-{Guid.NewGuid():N}.txt");
        try
        {
            using (var log = new TerminalSessionLog(path))
            {
                log.Write($"{Esc}[1;32mok{Esc}[0m done\r\n{Esc}]0;title{Bel}");
                // A sequence split between two reads is still removed.
                log.Write($"next {Esc}[3");
                log.Write("1mred\r\n");
            }

            File.ReadAllText(path).ReplaceLineEndings("\n").Should().Contain("ok done\n").And.Contain("next red\n")
                .And.NotContain(Esc).And.NotContain("title");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
