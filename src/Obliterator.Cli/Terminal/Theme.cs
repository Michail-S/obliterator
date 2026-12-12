namespace Obliterator.Cli.Terminal;

/// <summary>
/// The palette (the desktop app's dark theme) and the helpers that paint text with it. Configured once at
/// start-up from <see cref="TerminalCaps"/>; with styles off every helper returns its text unchanged.
/// </summary>
internal static class Theme
{
    public static readonly Rgb Accent = Rgb.Parse("#3ACFA4");
    public static readonly Rgb Ink = Rgb.Parse("#1FB98E");
    public static readonly Rgb Danger = Rgb.Parse("#E34850");
    public static readonly Rgb Warning = Rgb.Parse("#E68619");
    public static readonly Rgb Success = Rgb.Parse("#33AB84");

    public static ColorLevel Colors { get; private set; }
    public static bool Styles { get; private set; }
    public static Glyphs G { get; private set; } = Glyphs.Ascii;

    public static void Configure(TerminalCaps caps)
    {
        Colors = caps.Colors;
        Styles = caps.Styles;
        G = caps.Glyphs;
    }

    public static string Paint(string text, Rgb color) =>
        Colors == ColorLevel.None || text.Length == 0 ? text : Ansi.Fg(color, Colors) + text + "\x1b[39m";

    public static string Bold(string text) => Styles && text.Length > 0 ? "\x1b[1m" + text + "\x1b[22m" : text;
    public static string Dim(string text) => Styles && text.Length > 0 ? "\x1b[2m" + text + "\x1b[22m" : text;
    public static string Italic(string text) => Styles && text.Length > 0 ? "\x1b[3m" + text + "\x1b[23m" : text;
    public static string Underline(string text) => Styles && text.Length > 0 ? "\x1b[4m" + text + "\x1b[24m" : text;

    public static string Accented(string text) => Paint(text, Accent);
    public static string Good(string text) => Paint(text, Success);
    public static string Caution(string text) => Paint(text, Warning);
    public static string Bad(string text) => Paint(text, Danger);

    /// <summary>A heading: bold, in the accent colour.</summary>
    public static string Title(string text) => Bold(Accented(text));

    /// <summary>
    /// Our own text (level names, descriptions) uses typographic quotes, dashes and symbols. On a terminal that can
    /// only show ASCII they become their plain equivalents rather than garbage.
    /// </summary>
    public static string Fold(string text)
    {
        if (G != Glyphs.Ascii || text.All(char.IsAscii)) return text;
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            sb.Append(c switch
            {
                '“' or '”' or '„' => "\"",
                '‘' or '’' => "'",
                '–' or '—' or '‑' => "-",
                '×' => "x",
                '·' or '•' => "-",
                '…' => "...",
                '→' => "->",
                _ when char.IsAscii(c) => c.ToString(),
                _ => "?",
            });
        }
        return sb.ToString();
    }

    public static string CheckMark => Good(G.Check);
    public static string CrossMark => Bad(G.Cross);
    public static string WarnMark => Caution(G.Warn);
}
