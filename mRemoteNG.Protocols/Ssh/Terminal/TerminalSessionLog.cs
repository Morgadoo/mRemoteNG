using System.Text;

namespace mRemoteNG.Protocols.Ssh.Terminal;

/// <summary>
/// Writes a terminal's output to a text file as readable text: escape sequences and control characters are left
/// out (PuTTY's "printable output"). Not thread-safe; the view calls it under its lock.
/// </summary>
internal sealed class TerminalSessionLog : IDisposable
{
    private enum State { Text, Escape, Intermediate, Csi, String, StringEscape }

    private readonly StreamWriter _writer;
    private readonly StringBuilder _pending = new();
    private State _state;

    public TerminalSessionLog(string path)
    {
        Path = path;
        _writer = new StreamWriter(path, append: true, new UTF8Encoding(false));
        _writer.WriteLine($"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");
        _writer.Flush();
    }

    public string Path { get; }

    public void Write(string text)
    {
        _pending.Clear();
        foreach (char c in text)
            Append(c);
        if (_pending.Length == 0)
            return;
        _writer.Write(_pending);
        // Flushed at once, so the log is complete when the connection or the app dies.
        _writer.Flush();
    }

    private void Append(char c)
    {
        switch (_state)
        {
            case State.Text:
                if (c == '\x1b') _state = State.Escape;
                else if (c == '\n') _pending.Append(Environment.NewLine);
                else if (c == '\t' || !char.IsControl(c)) _pending.Append(c);
                break;
            case State.Escape:
                _state = c switch
                {
                    '[' => State.Csi,
                    ']' or 'P' or 'X' or '^' or '_' => State.String,
                    >= ' ' and <= '/' => State.Intermediate,
                    '\x1b' => State.Escape,
                    _ => State.Text,
                };
                break;
            case State.Intermediate:
                _state = State.Text;
                break;
            case State.Csi:
                if (c is >= '@' and <= '~') _state = State.Text;
                break;
            case State.String:
                if (c == '\a') _state = State.Text;
                else if (c == '\x1b') _state = State.StringEscape;
                break;
            case State.StringEscape:
                _state = c == '\\' ? State.Text : State.String;
                break;
        }
    }

    public void Dispose() => _writer.Dispose();
}
