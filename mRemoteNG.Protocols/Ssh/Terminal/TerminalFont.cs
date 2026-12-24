using System.Globalization;
using Avalonia.Media;

namespace mRemoteNG.Protocols.Ssh.Terminal;

/// <summary>
/// The four styles of a terminal font at one size: cell metrics rounded to device pixels, and glyph lookup with
/// fallback fonts. Glyphs are cached, so drawing a run of text needs no text shaping or layout.
/// </summary>
internal sealed class TerminalFont
{
    private readonly Typeface[] _typefaces;
    private readonly IGlyphTypeface?[] _glyphTypefaces = new IGlyphTypeface?[4];
    private readonly Dictionary<(int CodePoint, int Style), (IGlyphTypeface Typeface, ushort Glyph)?> _glyphs = [];

    public TerminalFont(string family, double size, double scaling)
    {
        Size = size;
        Scaling = scaling > 0 ? scaling : 1;
        var families = new FontFamily(string.IsNullOrWhiteSpace(family)
            ? TerminalOptions.DefaultFontFamily
            : $"{family.Trim()}, {TerminalOptions.DefaultFontFamily}");
        _typefaces =
        [
            new(families),
            new(families, FontStyle.Normal, FontWeight.Bold),
            new(families, FontStyle.Italic),
            new(families, FontStyle.Italic, FontWeight.Bold),
        ];
        for (int i = 0; i < _typefaces.Length; i++)
        {
            if (FontManager.Current.TryGetGlyphTypeface(_typefaces[i], out var glyphTypeface))
                _glyphTypefaces[i] = glyphTypeface;
        }

        if (_glyphTypefaces[0] is not { } regular || !regular.TryGetGlyph('M', out var m) || regular.Metrics.DesignEmHeight <= 0)
            return;

        // Whole device pixels keep glyph spacing even and cell backgrounds free of seams.
        double em = size / regular.Metrics.DesignEmHeight;
        double advance = regular.GetGlyphAdvance(m) * em;
        double ascent = Math.Abs(regular.Metrics.Ascent) * em;
        double height = (Math.Abs(regular.Metrics.Ascent) + Math.Abs(regular.Metrics.Descent) + regular.Metrics.LineGap) * em;
        if (advance <= 0 || height <= 0)
            return;
        CellWidth = Math.Max(1, Math.Round(advance * Scaling)) / Scaling;
        CellHeight = Math.Max(1, Math.Ceiling(height * Scaling)) / Scaling;
        Baseline = Math.Round(ascent * Scaling) / Scaling;
        IsUsable = true;
    }

    public double Size { get; }
    public double Scaling { get; }
    public double CellWidth { get; } = 8;
    public double CellHeight { get; } = 16;
    public double Baseline { get; } = 13;

    /// <summary>One device pixel in layout units.</summary>
    public double Pixel => 1 / Scaling;

    /// <summary>False when no font could be loaded (then only backgrounds are drawn).</summary>
    public bool IsUsable { get; }

    public static int StyleIndex(TerminalAttributes attributes) =>
        (attributes.Has(TerminalStyle.Bold) ? 1 : 0) + (attributes.Has(TerminalStyle.Italic) ? 2 : 0);

    /// <summary>The glyph for a character, from this font or from the first installed font that has it.</summary>
    public bool TryGetGlyph(int codePoint, int style, out IGlyphTypeface typeface, out ushort glyph)
    {
        if (!_glyphs.TryGetValue((codePoint, style), out var found))
        {
            found = FindGlyph(codePoint, style);
            _glyphs[(codePoint, style)] = found;
        }
        (typeface, glyph) = found.GetValueOrDefault();
        return found.HasValue;
    }

    private (IGlyphTypeface, ushort)? FindGlyph(int codePoint, int style)
    {
        if (_glyphTypefaces[style] is { } own && own.TryGetGlyph((uint)codePoint, out var glyph) && glyph != 0)
            return (own, glyph);

        var wanted = _typefaces[style];
        if (FontManager.Current.TryMatchCharacter(codePoint, wanted.Style, wanted.Weight, wanted.Stretch, wanted.FontFamily,
                CultureInfo.CurrentUICulture, out var match)
            && FontManager.Current.TryGetGlyphTypeface(match, out var fallback)
            && fallback.TryGetGlyph((uint)codePoint, out glyph) && glyph != 0)
        {
            return (fallback, glyph);
        }
        return _glyphTypefaces[style] is { } last ? (last, (ushort)0) : null;
    }
}
