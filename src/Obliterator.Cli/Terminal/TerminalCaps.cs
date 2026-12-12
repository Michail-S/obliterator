namespace Obliterator.Cli.Terminal;

/// <summary>The user's --color choice.</summary>
internal enum ColorChoice { Auto, Always, Never }

/// <summary>What is known about the process's terminal before deciding how to draw.</summary>
internal sealed record TerminalFacts(
    bool IsWindows,
    bool StdinIsTerminal,
    bool StdoutIsTerminal,
    bool StderrIsTerminal,
    bool VirtualTerminal,
    Func<string, string?> Env);

/// <summary>How output is drawn: colour depth, whether escape sequences may be used, and which symbols.</summary>
internal sealed record TerminalCaps(
    bool StdinIsTerminal,
    bool StdoutIsTerminal,
    bool StderrIsTerminal,
    ColorLevel Colors,
    bool Styles,
    bool CursorControl,
    Glyphs Glyphs)
{
    /// <summary>A terminal for tests and redirected output: plain text, ASCII symbols.</summary>
    public static readonly TerminalCaps Plain = new(false, false, false, ColorLevel.None, false, false, Glyphs.Ascii);

    public static TerminalCaps Detect(TerminalFacts f, ColorChoice choice, bool forceAscii)
    {
        string term = f.Env("TERM") ?? "";
        bool dumb = term.Equals("dumb", StringComparison.OrdinalIgnoreCase);
        // On Windows, escape sequences work only once virtual terminal processing could be switched on.
        bool ansiCapable = !dumb && (!f.IsWindows || f.VirtualTerminal) && (f.IsWindows || term.Length > 0);
        bool anyTerminal = f.StdoutIsTerminal || f.StderrIsTerminal;

        bool styles = choice switch
        {
            ColorChoice.Never => false,
            ColorChoice.Always => true,
            _ => anyTerminal && ansiCapable,
        };

        ColorLevel colors = ColorLevel.None;
        bool noColor = !string.IsNullOrEmpty(f.Env("NO_COLOR")); // https://no-color.org
        if (choice == ColorChoice.Always || (styles && !noColor))
            colors = ForcedLevel(f.Env("FORCE_COLOR")) ?? DetectLevel(f, term);
        if (choice == ColorChoice.Always && colors == ColorLevel.None) colors = ColorLevel.Basic;
        if (choice == ColorChoice.Never) colors = ColorLevel.None;

        return new TerminalCaps(
            f.StdinIsTerminal, f.StdoutIsTerminal, f.StderrIsTerminal,
            colors, styles,
            CursorControl: anyTerminal && ansiCapable,
            Glyphs: forceAscii || !string.IsNullOrEmpty(f.Env("OBLITERATOR_ASCII")) ? Glyphs.Ascii : DetectGlyphs(f, term, dumb));
    }

    private static ColorLevel? ForcedLevel(string? force) => force switch
    {
        "0" or "false" => ColorLevel.None,
        "1" or "true" or "" => null, // "on", depth still detected
        "2" => ColorLevel.Ansi256,
        "3" => ColorLevel.TrueColor,
        _ => null,
    };

    private static ColorLevel DetectLevel(TerminalFacts f, string term)
    {
        string colorTerm = f.Env("COLORTERM") ?? "";
        if (colorTerm.Equals("truecolor", StringComparison.OrdinalIgnoreCase) || colorTerm.Equals("24bit", StringComparison.OrdinalIgnoreCase))
            return ColorLevel.TrueColor;
        // The Windows console host has drawn 24-bit colour since Windows 10 1703, and Windows Terminal always.
        if (f.IsWindows) return ColorLevel.TrueColor;
        string program = f.Env("TERM_PROGRAM") ?? "";
        if (program is "Apple_Terminal") return ColorLevel.Ansi256;
        if (program is "iTerm.app" or "vscode" or "WezTerm" or "Hyper" or "ghostty" or "rio") return ColorLevel.TrueColor;
        if (term.Contains("direct", StringComparison.Ordinal) || term.Contains("truecolor", StringComparison.Ordinal)
            || term.StartsWith("xterm-kitty", StringComparison.Ordinal) || term.StartsWith("alacritty", StringComparison.Ordinal)
            || term.StartsWith("foot", StringComparison.Ordinal) || term.StartsWith("wezterm", StringComparison.Ordinal)
            || term.StartsWith("xterm-ghostty", StringComparison.Ordinal))
            return ColorLevel.TrueColor;
        if (term.Contains("256", StringComparison.Ordinal)) return ColorLevel.Ansi256;
        return ColorLevel.Basic;
    }

    private static Glyphs DetectGlyphs(TerminalFacts f, string term, bool dumb)
    {
        if (dumb) return Glyphs.Ascii;
        if (f.IsWindows)
        {
            // Windows Terminal, VS Code and other modern hosts render the full set; the classic console host
            // (still the default on Windows 10 and Server) has no font fallback, so stay within Consolas.
            bool modernHost = !string.IsNullOrEmpty(f.Env("WT_SESSION")) || !string.IsNullOrEmpty(f.Env("TERM_PROGRAM"))
                              || string.Equals(f.Env("ConEmuANSI"), "ON", StringComparison.OrdinalIgnoreCase);
            return modernHost ? Glyphs.Rich : Glyphs.Basic;
        }
        if (term is "linux" or "vt100" or "vt102" or "vt220" or "ansi" or "cons25") return Glyphs.Basic;
        // An explicitly non-UTF-8 locale means a terminal that can't show Unicode. An unset or "C" locale is
        // common on servers reached from perfectly capable terminals, so it doesn't count.
        string locale = f.Env("LC_ALL") is { Length: > 0 } all ? all
            : f.Env("LC_CTYPE") is { Length: > 0 } ctype ? ctype
            : f.Env("LANG") ?? "";
        int dot = locale.IndexOf('.');
        if (dot >= 0)
        {
            string charset = locale[(dot + 1)..];
            int at = charset.IndexOf('@');
            if (at >= 0) charset = charset[..at];
            if (!charset.Replace("-", "", StringComparison.Ordinal).Equals("utf8", StringComparison.OrdinalIgnoreCase))
                return Glyphs.Ascii;
        }
        return Glyphs.Rich;
    }
}
