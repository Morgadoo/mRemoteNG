using System.Text;
using FluentAssertions;
using mRemoteNG.Protocols.Ssh.Terminal;
using Xunit;

namespace mRemoteNG.Tests.CrossPlatform.Protocols.Ssh;

public sealed class ScrollbackBufferTests
{
    private static TerminalCell[] Line(char c) => [new TerminalCell(new Rune(c), TerminalAttributes.Default)];

    private static string Text(ScrollbackBuffer buffer) => string.Concat(buffer.Select(TerminalScreen.RowToString));

    private static ScrollbackBuffer Filled(int capacity, string lines)
    {
        var buffer = new ScrollbackBuffer(capacity);
        foreach (var c in lines)
            buffer.Add(Line(c));
        return buffer;
    }

    [Fact]
    public void Full_DropsTheOldestLine_AndHandsItBackForReuse()
    {
        var buffer = new ScrollbackBuffer(2);
        var first = Line('a');

        buffer.Add(first).Should().BeNull();
        buffer.Add(Line('b')).Should().BeNull();
        buffer.Add(Line('c')).Should().BeSameAs(first);

        Text(buffer).Should().Be("bc");
        TerminalScreen.RowToString(buffer[0]).Should().Be("b");
        buffer.Dropped.Should().Be(1);
    }

    [Theory]
    [InlineData(3, "efg", 4)] // shrinking keeps the newest lines
    [InlineData(10, "cdefg", 2)] // growing keeps all, in order, after the ring has wrapped
    public void SetCapacity_KeepsTheNewestLinesInOrder(int capacity, string expected, long dropped)
    {
        var buffer = Filled(5, "abcdefg");

        buffer.SetCapacity(capacity);

        Text(buffer).Should().Be(expected);
        buffer.Dropped.Should().Be(dropped);
        buffer.Add(Line('h'));
        Text(buffer).Should().EndWith("h");
    }

    [Fact]
    public void ZeroCapacity_KeepsNothing()
    {
        var buffer = Filled(0, "abc");

        buffer.Count.Should().Be(0);
    }

    [Fact]
    public void Index_OutOfRange_Throws()
    {
        var buffer = Filled(5, "ab");

        buffer.Invoking(b => b[2]).Should().Throw<ArgumentOutOfRangeException>();
        buffer.Invoking(b => b[-1]).Should().Throw<ArgumentOutOfRangeException>();
    }
}
