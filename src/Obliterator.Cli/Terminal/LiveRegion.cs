using System.Text;

namespace Obliterator.Cli.Terminal;

/// <summary>
/// A block of lines at the bottom of the output that is redrawn in place (menus, prompts, progress), below
/// whatever was printed before, which stays in the scrollback. Lines are cut to the window width so they never
/// wrap, and the block is kept shorter than the window so its top never scrolls out of reach of the cursor.
/// </summary>
internal sealed class LiveRegion(ITerminal terminal, TextWriter output)
{
    private List<string> _lines = new();
    private int _cursorLine;   // the line the cursor was left on
    private int _renderedWidth;

    public bool IsEmpty => _lines.Count == 0;

    /// <summary>Draws <paramref name="lines"/> in place of the previous frame and leaves the cursor at the end of the last line, or at <paramref name="cursor"/> (line, column) when given.</summary>
    public void Render(IReadOnlyList<string> lines, (int Line, int Column)? cursor = null)
    {
        int width = Math.Max(10, terminal.Width);
        int maxLines = Math.Max(1, terminal.Height - 1);
        var frame = new List<string>(Math.Min(lines.Count, maxLines));
        // Too tall: keep the end, which holds the selection and the key hints in every view.
        int skip = Math.Max(0, lines.Count - maxLines);
        for (int i = skip; i < lines.Count; i++) frame.Add(Text.Truncate(lines[i], width - 1));
        if (frame.Count == 0) frame.Add("");

        var sb = new StringBuilder(1024);
        sb.Append(Ansi.BeginFrame);
        MoveToTop(sb, width);
        for (int i = 0; i < frame.Count; i++)
        {
            sb.Append(frame[i]).Append(Ansi.Reset).Append(Ansi.EraseLine);
            if (i < frame.Count - 1) sb.Append("\r\n");
        }
        sb.Append(Ansi.EraseDown);

        _cursorLine = frame.Count - 1;
        if (cursor is { } c)
        {
            int line = Math.Clamp(c.Line - skip, 0, frame.Count - 1);
            sb.Append(Ansi.Up(frame.Count - 1 - line)).Append(Ansi.Column(Math.Min(c.Column, width - 1) + 1));
            _cursorLine = line;
        }
        sb.Append(Ansi.EndFrame);
        output.Write(sb.ToString());
        output.Flush();
        _lines = frame;
        _renderedWidth = width;
    }

    /// <summary>Erases the block; the cursor ends where it started.</summary>
    public void Clear()
    {
        if (_lines.Count == 0) return;
        var sb = new StringBuilder();
        MoveToTop(sb, Math.Max(10, terminal.Width));
        sb.Append(Ansi.EraseDown);
        output.Write(sb.ToString());
        output.Flush();
        _lines = new List<string>();
        _cursorLine = 0;
    }

    /// <summary>Keeps the block as ordinary output and starts a fresh one below it.</summary>
    public void Commit()
    {
        if (_lines.Count == 0) return;
        output.Write(Ansi.Down(_lines.Count - 1 - _cursorLine) + "\r\n");
        output.Flush();
        _lines = new List<string>();
        _cursorLine = 0;
    }

    /// <summary>Moves from wherever the cursor was left to the first column of the block's first row.</summary>
    private void MoveToTop(StringBuilder sb, int width)
    {
        if (_lines.Count == 0) return;
        // If the window got narrower, terminals that reflow have wrapped the old lines onto more rows.
        int rows = 0;
        for (int i = 0; i < _cursorLine; i++) rows += RowsFor(_lines[i], width);
        if (width < _renderedWidth) rows += RowsFor(_lines[_cursorLine], width) - 1;
        rows = Math.Min(rows, Math.Max(0, terminal.Height - 1));
        sb.Append('\r').Append(Ansi.Up(rows));
    }

    private static int RowsFor(string line, int width) => Math.Max(1, (Text.Width(line) + width - 1) / width);
}
