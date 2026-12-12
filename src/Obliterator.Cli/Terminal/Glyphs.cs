namespace Obliterator.Cli.Terminal;

/// <summary>
/// The symbols the interface draws with, in three tiers: full Unicode for modern terminals, the WGL4 /
/// code page 437 subset that every console font has (Windows console host with Consolas, the Linux virtual
/// console), and plain ASCII.
/// </summary>
internal sealed class Glyphs
{
    public required string Name { get; init; }
    public required string Pointer { get; init; }
    public required string Check { get; init; }
    public required string Cross { get; init; }
    public required string Warn { get; init; }
    public required string Bullet { get; init; }
    public required string Dot { get; init; }
    public required string Ellipsis { get; init; }
    public required string Marked { get; init; }
    public required string Unmarked { get; init; }
    public required string RadioOn { get; init; }
    public required string RadioOff { get; init; }
    public required string Arrow { get; init; }
    public required string Left { get; init; }
    public required string Up { get; init; }
    public required string Down { get; init; }
    public required string LevelOn { get; init; }
    public required string LevelOff { get; init; }
    public required string Rule { get; init; }
    public required string[] Spinner { get; init; }
    public required char BarFull { get; init; }
    public required char BarEmpty { get; init; }
    /// <summary>Eighth blocks for a smooth progress bar edge, or empty when the font lacks them.</summary>
    public required string[] BarPartials { get; init; }
    /// <summary>Whether ▀ ▄ █ are available, which the logo is drawn with.</summary>
    public required bool HalfBlocks { get; init; }

    public static readonly Glyphs Rich = new()
    {
        Name = "unicode",
        Pointer = "❯", Check = "✓", Cross = "✗", Warn = "!", Bullet = "•", Dot = "·", Ellipsis = "…",
        Marked = "◆", Unmarked = "◇", RadioOn = "●", RadioOff = "○", Arrow = "→", Left = "←", Up = "↑", Down = "↓", LevelOn = "■", LevelOff = "□", Rule = "─",
        Spinner = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"],
        BarFull = '█', BarEmpty = '░', BarPartials = ["▏", "▎", "▍", "▌", "▋", "▊", "▉"],
        HalfBlocks = true,
    };

    public static readonly Glyphs Basic = new()
    {
        Name = "basic",
        Pointer = "►", Check = "√", Cross = "×", Warn = "!", Bullet = "•", Dot = "·", Ellipsis = "…",
        Marked = "■", Unmarked = "□", RadioOn = "●", RadioOff = "○", Arrow = "→", Left = "←", Up = "↑", Down = "↓", LevelOn = "■", LevelOff = "□", Rule = "─",
        Spinner = ["|", "/", "-", "\\"],
        BarFull = '█', BarEmpty = '░', BarPartials = [],
        HalfBlocks = true,
    };

    public static readonly Glyphs Ascii = new()
    {
        Name = "ascii",
        Pointer = ">", Check = "+", Cross = "x", Warn = "!", Bullet = "*", Dot = "-", Ellipsis = "...",
        Marked = "[x]", Unmarked = "[ ]", RadioOn = "(*)", RadioOff = "( )", Arrow = "->", Left = "<-", Up = "^", Down = "v", LevelOn = "#", LevelOff = ".", Rule = "-",
        Spinner = ["|", "/", "-", "\\"],
        BarFull = '#', BarEmpty = '.', BarPartials = [],
        HalfBlocks = false,
    };
}
