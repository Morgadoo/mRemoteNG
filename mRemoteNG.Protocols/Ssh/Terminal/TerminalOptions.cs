using mRemoteNG.Core.Settings;

namespace mRemoteNG.Protocols.Ssh.Terminal;

/// <summary>
/// How terminals look and behave. One set for the whole application (<see cref="Current"/>): the app replaces it
/// when its settings or theme change, and every open terminal follows.
/// </summary>
public sealed record TerminalOptions
{
    public const double MinFontSize = AppSettings.MinTerminalFontSize;
    public const double MaxFontSize = AppSettings.MaxTerminalFontSize;
    public const int DefaultScrollbackLines = AppSettings.DefaultTerminalScrollback;

    /// <summary>The usual monospace fonts of each platform, best first.</summary>
    public const string DefaultFontFamily =
        "JetBrains Mono, Cascadia Mono, SF Mono, Menlo, DejaVu Sans Mono, Liberation Mono, Consolas, Courier New, monospace";

    private static TerminalOptions s_current = new();

    public static TerminalOptions Current
    {
        get => s_current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value == s_current)
                return;
            s_current = value;
            CurrentChanged?.Invoke();
        }
    }

    /// <summary>Raised on the thread that replaced <see cref="Current"/> (the UI thread in the app).</summary>
    public static event Action? CurrentChanged;

    /// <summary>Empty for <see cref="DefaultFontFamily"/>; otherwise a font tried before it.</summary>
    public string FontFamily { get; init; } = string.Empty;

    public double FontSize { get; init; } = 13;

    public TerminalColorScheme Scheme { get; init; } = TerminalColorScheme.Dark;

    public int ScrollbackLines { get; init; } = DefaultScrollbackLines;

    public TerminalCursorShape CursorShape { get; init; } = TerminalCursorShape.Block;

    public bool CursorBlink { get; init; }

    /// <summary>Copy the selection as soon as the mouse button is released.</summary>
    public bool CopyOnSelect { get; init; }

    public TerminalRightClick RightClick { get; init; } = TerminalRightClick.Menu;

    /// <summary>Ask before pasting several lines into a shell that would run them one by one.</summary>
    public bool ConfirmMultiLinePaste { get; init; } = true;

    /// <summary>Flash the terminal when a program rings the bell.</summary>
    public bool VisualBell { get; init; } = true;

    /// <summary>Let programs put text on the clipboard (OSC 52). Off by default: any server could do it.</summary>
    public bool AllowClipboardWrite { get; init; }
}
