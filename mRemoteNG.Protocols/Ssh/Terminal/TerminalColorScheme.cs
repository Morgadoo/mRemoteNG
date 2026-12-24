namespace mRemoteNG.Protocols.Ssh.Terminal;

/// <summary>
/// The colours of a terminal: default text and background, cursor, selection and the 16 ANSI colours. The rest
/// of the 256-colour palette (colour cube and grey ramp) is the same in every scheme. Colours are 0xRRGGBB.
/// </summary>
public sealed class TerminalColorScheme
{
    private readonly uint[] _table;

    public TerminalColorScheme(string name, uint foreground, uint background, uint cursor, uint selection, IReadOnlyList<uint> ansi)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(ansi.Count, 16);
        Name = name;
        Foreground = foreground;
        Background = background;
        Cursor = cursor;
        Selection = selection;
        _table = BuildTable(ansi);
    }

    public string Name { get; }
    public uint Foreground { get; }
    public uint Background { get; }
    public uint Cursor { get; }
    public uint Selection { get; }

    /// <summary>True when the background is dark (relative luminance below one half).</summary>
    public bool IsDark =>
        0.299 * (Background >> 16 & 0xFF) + 0.587 * (Background >> 8 & 0xFF) + 0.114 * (Background & 0xFF) < 128;

    /// <summary>0xRRGGBB for a palette index (0–255).</summary>
    public uint FromIndex(int index) => _table[Math.Clamp(index, 0, 255)];

    public uint Resolve(TerminalColor color, bool foreground) => color.Kind switch
    {
        TerminalColorKind.Indexed => FromIndex((int)color.Value),
        TerminalColorKind.Rgb => color.Value,
        _ => foreground ? Foreground : Background,
    };

    /// <summary>
    /// Effective foreground/background for a cell, applying inverse, hidden and xterm's
    /// "bold is bright" rule for the first eight colours.
    /// </summary>
    public (uint Foreground, uint Background) ResolveCell(TerminalAttributes attributes)
    {
        var fgColor = attributes.Foreground;
        if (attributes.Has(TerminalStyle.Bold) && fgColor.Kind == TerminalColorKind.Indexed && fgColor.Value < 8)
            fgColor = TerminalColor.Indexed((int)fgColor.Value + 8);

        uint fg = Resolve(fgColor, foreground: true);
        uint bg = Resolve(attributes.Background, foreground: false);
        if (attributes.Has(TerminalStyle.Inverse))
            (fg, bg) = (bg, fg);
        if (attributes.Has(TerminalStyle.Hidden))
            fg = bg;
        return (fg, bg);
    }

    // ── Built-in schemes ───────────────────────────────────────────────────

    /// <summary>The setting's value for "dark or light, like the application theme".</summary>
    public const string FollowTheme = "";

    /// <summary>The colours <see cref="TerminalPalette"/> has always used.</summary>
    public static TerminalColorScheme Classic { get; } = new("Classic", 0xD4D4D4, 0x1E1E1E, 0xD4D4D4, 0x264F78,
    [
        0x000000, 0xCD3131, 0x0DBC79, 0xE5E510, 0x2472C8, 0xBC3FBC, 0x11A8CD, 0xE5E5E5,
        0x666666, 0xF14C4C, 0x23D18B, 0xF5F543, 0x3B8EEA, 0xD670D6, 0x29B8DB, 0xFFFFFF,
    ]);

    /// <summary>Matches the application's dark theme.</summary>
    public static TerminalColorScheme Dark { get; } = new("mRemoteNG Dark", 0xE6E8EE, 0x14161B, 0x7AA7FF, 0x2C4470,
    [
        0x2A2F39, 0xF47067, 0x57C77A, 0xE0AF68, 0x6AA0FF, 0xC099FF, 0x56C8D8, 0xC5CAD5,
        0x6B7385, 0xFF8F87, 0x7FE0A0, 0xF4C97F, 0x8FB8FF, 0xD3B4FF, 0x7FDDEA, 0xFFFFFF,
    ]);

    /// <summary>Matches the application's light theme; every ANSI colour stays readable on white.</summary>
    public static TerminalColorScheme Light { get; } = new("mRemoteNG Light", 0x1D2129, 0xFFFFFF, 0x2F6FED, 0xC9DBFB,
    [
        0x1D2129, 0xC0262D, 0x1A7F37, 0x8A5A00, 0x1F5FD6, 0x8433C9, 0x0B7285, 0x57606A,
        0x6E7781, 0xD1242F, 0x1F8F3A, 0x9A6700, 0x2F6FED, 0x9A4DDB, 0x0F8599, 0x3B4350,
    ]);

    /// <summary>Every scheme that can be chosen by name.</summary>
    public static IReadOnlyList<TerminalColorScheme> All { get; } =
    [
        Dark,
        Light,
        Classic,
        new("PuTTY", 0xBBBBBB, 0x000000, 0x00FF00, 0x555555,
        [
            0x000000, 0xBB0000, 0x00BB00, 0xBBBB00, 0x0000BB, 0xBB00BB, 0x00BBBB, 0xBBBBBB,
            0x555555, 0xFF5555, 0x55FF55, 0xFFFF55, 0x5555FF, 0xFF55FF, 0x55FFFF, 0xFFFFFF,
        ]),
        new("Dracula", 0xF8F8F2, 0x282A36, 0xF8F8F2, 0x44475A,
        [
            0x21222C, 0xFF5555, 0x50FA7B, 0xF1FA8C, 0xBD93F9, 0xFF79C6, 0x8BE9FD, 0xF8F8F2,
            0x6272A4, 0xFF6E6E, 0x69FF94, 0xFFFFA5, 0xD6ACFF, 0xFF92DF, 0xA4FFFF, 0xFFFFFF,
        ]),
        new("Nord", 0xD8DEE9, 0x2E3440, 0xD8DEE9, 0x434C5E,
        [
            0x3B4252, 0xBF616A, 0xA3BE8C, 0xEBCB8B, 0x81A1C1, 0xB48EAD, 0x88C0D0, 0xE5E9F0,
            0x4C566A, 0xBF616A, 0xA3BE8C, 0xEBCB8B, 0x81A1C1, 0xB48EAD, 0x8FBCBB, 0xECEFF4,
        ]),
        new("One Dark", 0xABB2BF, 0x282C34, 0x528BFF, 0x3E4451,
        [
            0x282C34, 0xE06C75, 0x98C379, 0xE5C07B, 0x61AFEF, 0xC678DD, 0x56B6C2, 0xABB2BF,
            0x5C6370, 0xE06C75, 0x98C379, 0xE5C07B, 0x61AFEF, 0xC678DD, 0x56B6C2, 0xFFFFFF,
        ]),
        new("Gruvbox Dark", 0xEBDBB2, 0x282828, 0xEBDBB2, 0x504945,
        [
            0x282828, 0xCC241D, 0x98971A, 0xD79921, 0x458588, 0xB16286, 0x689D6A, 0xA89984,
            0x928374, 0xFB4934, 0xB8BB26, 0xFABD2F, 0x83A598, 0xD3869B, 0x8EC07C, 0xEBDBB2,
        ]),
        new("Solarized Dark", 0x839496, 0x002B36, 0x93A1A1, 0x0A4452,
        [
            0x073642, 0xDC322F, 0x859900, 0xB58900, 0x268BD2, 0xD33682, 0x2AA198, 0xEEE8D5,
            0x586E75, 0xCB4B16, 0x859900, 0xB58900, 0x839496, 0x6C71C4, 0x93A1A1, 0xFDF6E3,
        ]),
        new("Solarized Light", 0x586E75, 0xFDF6E3, 0x586E75, 0xE4DCC2,
        [
            0x073642, 0xDC322F, 0x859900, 0xB58900, 0x268BD2, 0xD33682, 0x2AA198, 0x657B83,
            0x586E75, 0xCB4B16, 0x859900, 0xB58900, 0x839496, 0x6C71C4, 0x93A1A1, 0x002B36,
        ]),
    ];

    /// <summary>The scheme called <paramref name="name"/>, or null (also for <see cref="FollowTheme"/>).</summary>
    public static TerminalColorScheme? Find(string? name) =>
        All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    private static uint[] BuildTable(IReadOnlyList<uint> ansi)
    {
        var table = new uint[256];
        for (int i = 0; i < 16; i++)
            table[i] = ansi[i];

        int[] levels = [0x00, 0x5F, 0x87, 0xAF, 0xD7, 0xFF];
        for (int i = 0; i < 216; i++)
        {
            int r = levels[i / 36], g = levels[i / 6 % 6], b = levels[i % 6];
            table[16 + i] = (uint)((r << 16) | (g << 8) | b);
        }

        for (int i = 0; i < 24; i++)
        {
            int v = 8 + i * 10;
            table[232 + i] = (uint)((v << 16) | (v << 8) | v);
        }

        return table;
    }
}
