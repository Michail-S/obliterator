using Obliterator.Cli.Terminal;

namespace Obliterator.Cli.UI;

/// <summary>The user pressed Ctrl+C, or input ended, while a prompt or menu was waiting.</summary>
internal sealed class UserQuitException : Exception
{
    public UserQuitException() : base("Interrupted.") { }
}

/// <summary>
/// The drawing surface for prompts and menus: a <see cref="LiveRegion"/> on the terminal's UI stream plus key
/// reading that turns Ctrl+C into <see cref="UserQuitException"/>, so every screen unwinds the same way.
/// </summary>
internal sealed class Ui
{
    public static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);

    public Ui(ITerminal terminal)
    {
        Term = terminal;
        Output = terminal.Ui ?? throw new InvalidOperationException("No terminal to draw on.");
        Region = new LiveRegion(terminal, Output);
    }

    public ITerminal Term { get; }
    public TextWriter Output { get; }
    public LiveRegion Region { get; }
    public int Width => Math.Max(20, Term.Width);
    public int Height => Math.Max(8, Term.Height);

    /// <summary>Lines left for a list once <paramref name="fixedLines"/> of header and footer are drawn.</summary>
    public int Room(int fixedLines) => Math.Max(3, Height - 1 - fixedLines);

    public void Draw(IReadOnlyList<string> lines, (int Line, int Column)? cursor = null)
    {
        Term.SetCursorVisible(cursor is not null);
        Region.Render(lines, cursor);
    }

    /// <summary>Waits for the next event. Ctrl+C and closed input throw <see cref="UserQuitException"/>.</summary>
    public KeyPress Read(TimeSpan? timeout = null)
    {
        var key = Term.ReadKey(timeout ?? TimeSpan.FromDays(1));
        if (key.Event is KeyEvent.Interrupt or KeyEvent.EndOfInput)
        {
            // Leave the screen tidy whichever prompt was showing: the caller just unwinds.
            Clear();
            throw new UserQuitException();
        }
        return key;
    }

    /// <summary>Erases the live block.</summary>
    public void Clear()
    {
        Region.Clear();
        Term.SetCursorVisible(true);
    }

    /// <summary>Replaces the live block with lines that stay in the scrollback.</summary>
    public void Print(IEnumerable<string> lines)
    {
        Region.Clear();
        Term.SetCursorVisible(true);
        foreach (var line in lines) Output.WriteLine(line);
        Output.Flush();
    }

    public void Print(params string[] lines) => Print((IEnumerable<string>)lines);

    /// <summary>A dim line of key hints, cut to the window.</summary>
    public static string Keys(params string[] hints) => "  " + Theme.Dim(string.Join("  " + Theme.G.Dot + "  ", hints));

    /// <summary>Key hints on as many lines as the window needs, so none is cut off.</summary>
    public static List<string> KeyLines(int width, params string[] hints)
    {
        string separator = "  " + Theme.G.Dot + "  ";
        var lines = new List<string>();
        var current = new List<string>();
        int used = 2;
        foreach (var hint in hints)
        {
            int extra = (current.Count > 0 ? Text.Width(separator) : 0) + Text.Width(hint);
            if (current.Count > 0 && used + extra > width - 1)
            {
                lines.Add(Keys([.. current]));
                current.Clear();
                used = 2;
                extra = Text.Width(hint);
            }
            current.Add(hint);
            used += extra;
        }
        if (current.Count > 0) lines.Add(Keys([.. current]));
        return lines;
    }

    /// <summary>
    /// A status mark and a message, wrapped to the window with continuation lines under the text rather than the
    /// mark. <paramref name="width"/> is <see cref="int.MaxValue"/> for output to a file or pipe: one line each.
    /// </summary>
    public static List<string> Status(string mark, string plain, int width, string indent = "  ", Func<string, string>? style = null)
    {
        string hang = indent + new string(' ', Text.Width(Text.Strip(mark)) + 1);
        var wrapped = width == int.MaxValue ? [plain] : Text.Wrap(plain, Math.Max(20, width - 1 - Text.Width(hang)));
        style ??= s => s;
        var lines = new List<string>(wrapped.Count);
        for (int i = 0; i < wrapped.Count; i++)
            lines.Add((i == 0 ? indent + mark + " " : hang) + style(wrapped[i]));
        return lines;
    }
}
