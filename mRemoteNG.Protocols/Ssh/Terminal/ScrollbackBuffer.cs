using System.Collections;

namespace mRemoteNG.Protocols.Ssh.Terminal;

/// <summary>
/// The lines that scrolled off the top of the screen, oldest first. A ring buffer: adding a line to a full
/// buffer replaces the oldest one in constant time (a list would move every remaining line).
/// </summary>
public sealed class ScrollbackBuffer(int capacity) : IReadOnlyList<TerminalCell[]>
{
    private const int InitialSize = 256;

    private TerminalCell[][] _lines = [];
    private int _start;

    public int Capacity { get; private set; } = Math.Max(0, capacity);

    public int Count { get; private set; }

    /// <summary>
    /// How many lines were dropped so far. <c>Dropped + index</c> identifies a line for as long as it exists,
    /// whatever is added after it (selections and search results are kept that way).
    /// </summary>
    public long Dropped { get; private set; }

    public TerminalCell[] this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            return _lines[(_start + index) % _lines.Length];
        }
    }

    /// <summary>Adds a line and returns the one it pushed out (which the caller may reuse), or null.</summary>
    public TerminalCell[]? Add(TerminalCell[] line)
    {
        if (Capacity == 0)
        {
            Dropped++;
            return line;
        }

        if (Count == Capacity)
        {
            var evicted = _lines[_start];
            _lines[_start] = line;
            _start = (_start + 1) % _lines.Length;
            Dropped++;
            return evicted;
        }

        if (Count == _lines.Length)
            Reallocate(Math.Min(Capacity, Math.Max(InitialSize, _lines.Length * 2)));
        _lines[(_start + Count) % _lines.Length] = line;
        Count++;
        return null;
    }

    public void Clear()
    {
        Dropped += Count;
        Count = 0;
        _start = 0;
        _lines = [];
    }

    /// <summary>Changes the limit, dropping the oldest lines that no longer fit.</summary>
    public void SetCapacity(int capacity)
    {
        capacity = Math.Max(0, capacity);
        if (capacity == Capacity)
            return;

        int excess = Math.Max(0, Count - capacity);
        if (excess > 0)
        {
            _start = (_start + excess) % _lines.Length;
            Count -= excess;
            Dropped += excess;
        }
        Capacity = capacity;
        // The ring must never be larger than the limit: Add() relies on a full ring wrapping at its length.
        Reallocate(Math.Min(capacity, Math.Max(Count, _lines.Length)));
    }

    public IEnumerator<TerminalCell[]> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void Reallocate(int size)
    {
        var lines = new TerminalCell[size][];
        for (int i = 0; i < Count; i++)
            lines[i] = _lines[(_start + i) % _lines.Length];
        _lines = lines;
        _start = 0;
    }
}
