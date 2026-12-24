using Avalonia;
using Avalonia.Media;

namespace mRemoteNG.Protocols.Ssh.Terminal;

/// <summary>
/// Draws block elements (U+2580–259F) and the plain light and heavy box-drawing lines as rectangles that fill the
/// cell exactly, so frames, bars and TUIs have no gaps whatever the font. Other characters are left to the font.
/// </summary>
internal static class BlockGlyphs
{
    /// <summary>Lines of U+2500–254B as up, right, down, left; the value is the character's weight (1 light, 2 heavy).</summary>
    private static readonly Dictionary<int, (bool Up, bool Right, bool Down, bool Left, int Weight)> Lines = new()
    {
        [0x2500] = (false, true, false, true, 1),
        [0x2501] = (false, true, false, true, 2),
        [0x2502] = (true, false, true, false, 1),
        [0x2503] = (true, false, true, false, 2),
        [0x250C] = (false, true, true, false, 1),
        [0x250F] = (false, true, true, false, 2),
        [0x2510] = (false, false, true, true, 1),
        [0x2513] = (false, false, true, true, 2),
        [0x2514] = (true, true, false, false, 1),
        [0x2517] = (true, true, false, false, 2),
        [0x2518] = (true, false, false, true, 1),
        [0x251B] = (true, false, false, true, 2),
        [0x251C] = (true, true, true, false, 1),
        [0x2523] = (true, true, true, false, 2),
        [0x2524] = (true, false, true, true, 1),
        [0x252B] = (true, false, true, true, 2),
        [0x252C] = (false, true, true, true, 1),
        [0x2533] = (false, true, true, true, 2),
        [0x2534] = (true, true, false, true, 1),
        [0x253B] = (true, true, false, true, 2),
        [0x253C] = (true, true, true, true, 1),
        [0x254B] = (true, true, true, true, 2),
    };

    /// <summary>The quadrants of U+2596–259F: 1 upper left, 2 upper right, 4 lower left, 8 lower right.</summary>
    private static readonly int[] Quadrants = [4, 8, 1, 1 | 4 | 8, 1 | 8, 1 | 2 | 4, 1 | 2 | 8, 2, 2 | 4, 2 | 4 | 8];

    public static bool Handles(int codePoint) =>
        codePoint is >= 0x2580 and <= 0x259F || (codePoint is >= 0x2500 and <= 0x254B && Lines.ContainsKey(codePoint));

    public static void Draw(DrawingContext context, int codePoint, Rect cell, IBrush brush, double pixel)
    {
        double Snap(double value) => Math.Round(value / pixel) * pixel;
        void Fill(double x1, double y1, double x2, double y2) =>
            context.FillRectangle(brush, new Rect(new Point(Snap(x1), Snap(y1)), new Point(Snap(x2), Snap(y2))));

        double left = cell.X, top = cell.Y, right = cell.Right, bottom = cell.Bottom;
        double width = cell.Width, height = cell.Height;

        if (Lines.TryGetValue(codePoint, out var line))
        {
            double thickness = Math.Max(1, Math.Round(height / 16 / pixel)) * line.Weight * pixel;
            double x = Snap(left + (width - thickness) / 2), y = Snap(top + (height - thickness) / 2);
            if (line.Up || line.Down)
                Fill(x, line.Up ? top : y, x + thickness, line.Down ? bottom : y + thickness);
            if (line.Left || line.Right)
                Fill(line.Left ? left : x, y, line.Right ? right : x + thickness, y + thickness);
            return;
        }

        switch (codePoint)
        {
            case 0x2580: Fill(left, top, right, top + height / 2); break;
            case >= 0x2581 and <= 0x2588: Fill(left, bottom - height * (codePoint - 0x2580) / 8, right, bottom); break;
            case >= 0x2589 and <= 0x258F: Fill(left, top, left + width * (0x2590 - codePoint) / 8, bottom); break;
            case 0x2590: Fill(left + width / 2, top, right, bottom); break;
            case >= 0x2591 and <= 0x2593:
                using (context.PushOpacity((codePoint - 0x2590) * 0.25))
                    Fill(left, top, right, bottom);
                break;
            case 0x2594: Fill(left, top, right, top + height / 8); break;
            case 0x2595: Fill(right - width / 8, top, right, bottom); break;
            case >= 0x2596 and <= 0x259F:
                int quadrants = Quadrants[codePoint - 0x2596];
                double middleX = left + width / 2, middleY = top + height / 2;
                if ((quadrants & 1) != 0) Fill(left, top, middleX, middleY);
                if ((quadrants & 2) != 0) Fill(middleX, top, right, middleY);
                if ((quadrants & 4) != 0) Fill(left, middleY, middleX, bottom);
                if ((quadrants & 8) != 0) Fill(middleX, middleY, right, bottom);
                break;
        }
    }
}
