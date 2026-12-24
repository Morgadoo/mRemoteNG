namespace mRemoteNG.Protocols.Ssh.Terminal;

/// <summary>
/// The default colours, for code that has no <see cref="TerminalColorScheme"/> of its own
/// (<see cref="TerminalColorScheme.Classic"/>).
/// </summary>
public static class TerminalPalette
{
    public const uint DefaultForeground = 0xD4D4D4;
    public const uint DefaultBackground = 0x1E1E1E;

    /// <summary>Returns 0xRRGGBB for a palette index (0–255).</summary>
    public static uint FromIndex(int index) => TerminalColorScheme.Classic.FromIndex(index);

    public static uint Resolve(TerminalColor color, bool foreground) => TerminalColorScheme.Classic.Resolve(color, foreground);

    /// <inheritdoc cref="TerminalColorScheme.ResolveCell"/>
    public static (uint Foreground, uint Background) ResolveCell(TerminalAttributes attributes) =>
        TerminalColorScheme.Classic.ResolveCell(attributes);
}
