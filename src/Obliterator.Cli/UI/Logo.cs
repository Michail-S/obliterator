using System.Text;
using Obliterator.Cli.Terminal;

namespace Obliterator.Cli.UI;

/// <summary>
/// The app icon (a bold "O" whose lower half is sliced into strips that drop away, mint on a green-black tile)
/// drawn in the terminal, after the desktop app's LogoRenderer and rasterised with supersampling. Each character
/// cell holds two pixels stacked vertically ("▀" in the top colour over the bottom colour as background), and a
/// cell is about twice as tall as it is wide, so the pixels come out square.
/// </summary>
internal static class Logo
{
    private static readonly Rgb[] Mint = [Rgb.Parse("#C6FFE9"), Rgb.Parse("#34E8BE"), Rgb.Parse("#0E9C7C")];
    private static readonly double[] MintStops = [0, 0.45, 1];
    private static readonly Rgb TileTop = Rgb.Parse("#12221E");
    private static readonly Rgb TileBottom = Rgb.Parse("#07110E");
    private static readonly double[] Drop = [0.15, 0.6, 0.3, 0.85, 0.45, 1.0, 0.25, 0.7];
    private const int Supersample = 6;

    /// <summary>One pixel: <see cref="Tile"/> false means transparent (the terminal's own background).</summary>
    internal readonly record struct Pixel(bool Tile, bool Mark, Rgb Color);

    /// <summary>The tile as <paramref name="size"/>×<paramref name="size"/> pixels.</summary>
    internal static Pixel[,] Rasterize(int size)
    {
        double s = size;
        // A terminal tile is only 20–32 pixels across, so the ring is a little larger and bolder than on the
        // desktop icon (outer 0.27, inner 0.54) to stay legible; the colours and the shredding are the same.
        double cx = s * 0.5, cy = s * 0.42, outer = s * 0.30, inner = outer * 0.5;
        double cut = cy + outer * 0.05;
        // The desktop renderer uses 4 even strips below 40 px, but terminal pixels are big and crisp, so 8 uneven
        // strips still read clearly from 28 px and look more like a shredder's output.
        int strips = size >= 28 ? 8 : 4;
        double stripW = 2 * outer / strips;
        double gap = Math.Max(0.55, s * 0.013);
        double radius = s * 0.2;
        double gradientTop = cy - outer, gradientSpan = outer * 2.6;

        var pixels = new Pixel[size, size];
        for (int py = 0; py < size; py++)
        {
            Rgb tileColor = Rgb.Lerp(TileTop, TileBottom, (py + 0.5) / s);
            Rgb markColor = Gradient((py + 0.5 - gradientTop) / gradientSpan);
            for (int px = 0; px < size; px++)
            {
                int tileHits = 0, markHits = 0;
                for (int sy = 0; sy < Supersample; sy++)
                for (int sx = 0; sx < Supersample; sx++)
                {
                    double x = px + (sx + 0.5) / Supersample, y = py + (sy + 0.5) / Supersample;
                    if (!InRoundedSquare(x, y, s, radius)) continue;
                    tileHits++;
                    if (InMark(x, y)) markHits++;
                }
                const int total = Supersample * Supersample;
                if (tileHits * 2 < total)
                {
                    pixels[py, px] = new Pixel(false, markHits * 2 >= total, markColor);
                    continue;
                }
                double coverage = (double)markHits / tileHits;
                pixels[py, px] = new Pixel(true, coverage >= 0.5, Rgb.Lerp(tileColor, markColor, coverage));
            }
        }
        return pixels;

        bool InRing(double x, double y)
        {
            double d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
            return d <= outer * outer && d >= inner * inner;
        }

        bool InMark(double x, double y)
        {
            if (y < cut) return InRing(x, y); // the intact top half
            int i = (int)Math.Floor((x - (cx - outer)) / stripW);
            if (i < 0 || i >= strips) return false;
            double x0 = cx - outer + i * stripW;
            if (x < x0 + gap / 2 || x > x0 + stripW - gap / 2) return false;
            if (y < cut + gap * 0.8 || y > cut + 2 * outer) return false;
            double drop = s * (strips == 4 ? 0.035 : 0.018 + 0.05 * Drop[i % Drop.Length]);
            return InRing(x, y - drop); // each strip shows the ring shifted down, clipped at the cut
        }
    }

    private static bool InRoundedSquare(double x, double y, double size, double r)
    {
        double qx = Math.Max(Math.Max(r - x, x - (size - r)), 0);
        double qy = Math.Max(Math.Max(r - y, y - (size - r)), 0);
        return qx * qx + qy * qy <= r * r;
    }

    private static Rgb Gradient(double t)
    {
        t = Math.Clamp(t, 0, 1);
        for (int i = 1; i < MintStops.Length; i++)
            if (t <= MintStops[i])
                return Rgb.Lerp(Mint[i - 1], Mint[i], (t - MintStops[i - 1]) / (MintStops[i] - MintStops[i - 1]));
        return Mint[^1];
    }

    /// <summary>
    /// The logo as lines of <paramref name="size"/> columns and <paramref name="size"/>/2 rows. With 256 or more
    /// colours it is the full tile; with 16 colours or none, just the mark's shape; in ASCII, the shape in letters.
    /// </summary>
    public static IReadOnlyList<string> Render(int size, ColorLevel colors, Glyphs glyphs)
    {
        size = Math.Max(8, size & ~1);
        var pixels = Rasterize(size);
        var lines = new List<string>(size / 2);
        bool tile = colors is (ColorLevel.TrueColor or ColorLevel.Ansi256) && glyphs.HalfBlocks;
        for (int row = 0; row < size; row += 2)
        {
            var sb = new StringBuilder(size * 24);
            string? fg = null, bg = null;
            for (int col = 0; col < size; col++)
            {
                var top = pixels[row, col];
                var bottom = pixels[row + 1, col];
                if (tile) AppendTileCell(sb, top, bottom, colors, ref fg, ref bg);
                else AppendShapeCell(sb, top, bottom, colors, glyphs, ref fg);
            }
            if (fg is not null || bg is not null) sb.Append(Ansi.Reset);
            lines.Add(sb.ToString());
        }
        return lines;
    }

    private static void AppendTileCell(StringBuilder sb, Pixel top, Pixel bottom, ColorLevel colors, ref string? fg, ref string? bg)
    {
        if (!top.Tile && !bottom.Tile)
        {
            SetBg(sb, null, ref bg);
            sb.Append(' ');
            return;
        }
        if (top.Tile && bottom.Tile)
        {
            SetFg(sb, Ansi.Fg(top.Color, colors), ref fg);
            SetBg(sb, Ansi.Bg(bottom.Color, colors), ref bg);
            sb.Append('▀');
            return;
        }
        // Only one half is on the tile (its rounded corners): draw that half, the other stays transparent.
        SetBg(sb, null, ref bg);
        var lit = top.Tile ? top : bottom;
        SetFg(sb, Ansi.Fg(lit.Color, colors), ref fg);
        sb.Append(top.Tile ? '▀' : '▄');
    }

    private static void AppendShapeCell(StringBuilder sb, Pixel top, Pixel bottom, ColorLevel colors, Glyphs glyphs, ref string? fg)
    {
        if (!top.Mark && !bottom.Mark)
        {
            sb.Append(' ');
            return;
        }
        if (colors != ColorLevel.None) SetFg(sb, Ansi.Fg(top.Mark ? top.Color : bottom.Color, colors), ref fg);
        if (glyphs.HalfBlocks) sb.Append(top.Mark && bottom.Mark ? '█' : top.Mark ? '▀' : '▄');
        else sb.Append(top.Mark && bottom.Mark ? '#' : top.Mark ? '"' : '.');
    }

    private static void SetFg(StringBuilder sb, string code, ref string? current)
    {
        if (code == current) return;
        sb.Append(code);
        current = code;
    }

    private static void SetBg(StringBuilder sb, string? code, ref string? current)
    {
        if (code == current) return;
        sb.Append(code ?? "\x1b[49m");
        current = code;
    }
}
