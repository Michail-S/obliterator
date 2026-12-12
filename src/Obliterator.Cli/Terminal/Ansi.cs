using System.Globalization;

namespace Obliterator.Cli.Terminal;

/// <summary>How many colours the terminal can show.</summary>
internal enum ColorLevel { None, Basic, Ansi256, TrueColor }

internal readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb Parse(string hex)
    {
        ReadOnlySpan<char> s = hex.AsSpan().TrimStart('#');
        if (s.Length != 6) throw new FormatException($"Not an RGB colour: {hex}");
        return new Rgb(
            byte.Parse(s[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(s[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    public static Rgb Lerp(Rgb a, Rgb b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new Rgb(Mix(a.R, b.R, t), Mix(a.G, b.G, t), Mix(a.B, b.B, t));

        static byte Mix(byte x, byte y, double t) => (byte)Math.Round(x + (y - x) * t);
    }
}

/// <summary>Escape sequences (ECMA-48 / xterm), with colours reduced to what the terminal supports.</summary>
internal static class Ansi
{
    public const string Reset = "\x1b[0m";
    public const string EraseLine = "\x1b[K";
    public const string EraseDown = "\x1b[J";
    public const string HideCursor = "\x1b[?25l";
    public const string ShowCursor = "\x1b[?25h";
    /// <summary>Synchronized output (DEC mode 2026): the terminal shows a frame only once it is complete, so redraws don't flicker. Ignored where unsupported.</summary>
    public const string BeginFrame = "\x1b[?2026h";
    public const string EndFrame = "\x1b[?2026l";

    public static string Up(int rows) => rows > 0 ? "\x1b[" + rows.ToString(CultureInfo.InvariantCulture) + "A" : "";
    public static string Down(int rows) => rows > 0 ? "\x1b[" + rows.ToString(CultureInfo.InvariantCulture) + "B" : "";
    /// <summary>Moves to a 1-based column on the current row.</summary>
    public static string Column(int column) => "\x1b[" + Math.Max(1, column).ToString(CultureInfo.InvariantCulture) + "G";

    public static string Fg(Rgb c, ColorLevel level) => level switch
    {
        ColorLevel.TrueColor => $"\x1b[38;2;{c.R};{c.G};{c.B}m",
        ColorLevel.Ansi256 => $"\x1b[38;5;{To256(c)}m",
        ColorLevel.Basic => To16(c) is var i && i < 8 ? $"\x1b[{30 + i}m" : $"\x1b[{90 + i - 8}m",
        _ => "",
    };

    public static string Bg(Rgb c, ColorLevel level) => level switch
    {
        ColorLevel.TrueColor => $"\x1b[48;2;{c.R};{c.G};{c.B}m",
        ColorLevel.Ansi256 => $"\x1b[48;5;{To256(c)}m",
        ColorLevel.Basic => To16(c) is var i && i < 8 ? $"\x1b[{40 + i}m" : $"\x1b[{100 + i - 8}m",
        _ => "",
    };

    private static readonly int[] CubeLevels = [0, 95, 135, 175, 215, 255];

    /// <summary>Nearest colour in the xterm 256-colour palette (the 6×6×6 cube or the grey ramp).</summary>
    public static int To256(Rgb c)
    {
        int ri = NearestCube(c.R), gi = NearestCube(c.G), bi = NearestCube(c.B);
        var cube = new Rgb((byte)CubeLevels[ri], (byte)CubeLevels[gi], (byte)CubeLevels[bi]);
        int grey = (c.R + c.G + c.B) / 3;
        int greyIndex = Math.Clamp((grey - 8 + 5) / 10, 0, 23);
        byte greyLevel = (byte)(8 + greyIndex * 10);
        var greyRgb = new Rgb(greyLevel, greyLevel, greyLevel);
        return Distance(c, greyRgb) < Distance(c, cube) ? 232 + greyIndex : 16 + 36 * ri + 6 * gi + bi;

        static int NearestCube(byte v)
        {
            int best = 0;
            for (int i = 1; i < CubeLevels.Length; i++)
                if (Math.Abs(CubeLevels[i] - v) < Math.Abs(CubeLevels[best] - v)) best = i;
            return best;
        }
    }

    // The xterm defaults; terminals theme these, so only the hue family matters.
    private static readonly Rgb[] Basic16 =
    [
        new(0, 0, 0), new(205, 0, 0), new(0, 205, 0), new(205, 205, 0), new(0, 0, 238), new(205, 0, 205), new(0, 205, 205), new(229, 229, 229),
        new(127, 127, 127), new(255, 0, 0), new(0, 255, 0), new(255, 255, 0), new(92, 92, 255), new(255, 0, 255), new(0, 255, 255), new(255, 255, 255),
    ];

    /// <summary>Nearest of the 16 basic colours (0–7 normal, 8–15 bright).</summary>
    public static int To16(Rgb c)
    {
        int best = 0;
        for (int i = 1; i < Basic16.Length; i++)
            if (Distance(c, Basic16[i]) < Distance(c, Basic16[best])) best = i;
        return best;
    }

    private static int Distance(Rgb a, Rgb b)
    {
        int dr = a.R - b.R, dg = a.G - b.G, db = a.B - b.B;
        return dr * dr + dg * dg + db * db;
    }
}
