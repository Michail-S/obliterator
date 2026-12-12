using Obliterator.Cli.Terminal;

namespace Obliterator.Cli.UI;

/// <summary>
/// Aligned columns for listings. One column may be marked flexible: it is shortened (in the middle, for paths)
/// or wrapped onto more lines when the table is wider than the window. Output to a pipe or file is never shortened.
/// </summary>
internal sealed class Table
{
    /// <summary>A wrapping column narrower than this is moved under its row instead.</summary>
    private const int MinWrapWidth = 16;
    private const string StackIndent = "    ";

    private readonly List<Column> _columns = new();
    private readonly List<string[]> _rows = new();

    private sealed record Column(string Header, bool Right, bool Flex, bool Path, bool Wrap);

    /// <param name="flex">This column gives way when the table is too wide.</param>
    /// <param name="path">Shorten in the middle, keeping both ends of a path.</param>
    /// <param name="wrap">Wrap onto more lines instead of shortening (plain text only).</param>
    public Table Add(string header, bool right = false, bool flex = false, bool path = false, bool wrap = false)
    {
        _columns.Add(new Column(header, right, flex || wrap, path, wrap));
        return this;
    }

    public void Row(params string[] cells)
    {
        if (cells.Length != _columns.Count) throw new ArgumentException("Wrong number of cells.", nameof(cells));
        _rows.Add(cells);
    }

    public int Count => _rows.Count;

    /// <summary>The table as lines no wider than <paramref name="width"/> where possible.</summary>
    public List<string> Render(int width = int.MaxValue, string indent = "  ", bool header = true)
    {
        int n = _columns.Count;
        var widths = new int[n];
        for (int c = 0; c < n; c++)
        {
            widths[c] = header ? Text.Width(_columns[c].Header) : 0;
            foreach (var row in _rows) widths[c] = Math.Max(widths[c], Text.Width(row[c]));
        }

        int flex = _columns.FindIndex(c => c.Flex);
        long total = indent.Length + widths.Sum() + 2L * (n - 1);
        if (flex >= 0 && total > width - 1)
        {
            int fitted = widths[flex] - (int)Math.Min(int.MaxValue, total - (width - 1));
            if (_columns[flex].Wrap && flex == n - 1 && fitted < MinWrapWidth) return Stacked(width, indent, header);
            widths[flex] = Math.Max(Math.Min(widths[flex], 8), fitted);
        }

        var lines = new List<string>(_rows.Count + 1);
        if (header) lines.Add(indent + Theme.Dim(Line(_columns.Select(c => c.Header).ToArray(), widths).TrimEnd()));
        foreach (var row in _rows)
        {
            if (flex >= 0 && _columns[flex].Wrap && Text.Width(row[flex]) > widths[flex])
            {
                // The first piece goes on the row, the rest on lines of their own under it.
                var pieces = Text.Wrap(Text.Strip(row[flex]), Math.Max(1, widths[flex]));
                for (int p = 0; p < pieces.Count; p++)
                {
                    var cells = p == 0 ? (string[])row.Clone() : Enumerable.Repeat("", n).ToArray();
                    cells[flex] = pieces[p];
                    lines.Add(indent + Line(cells, widths));
                }
                continue;
            }
            lines.Add(indent + Line(row, widths));
        }
        return lines;
    }

    /// <summary>For narrow windows: each row's other cells on one line, the wrapping text indented under it.</summary>
    private List<string> Stacked(int width, string indent, bool header)
    {
        int n = _columns.Count;
        var lines = new List<string>(_rows.Count * 2 + 1);
        int textWidth = Math.Max(MinWrapWidth, width - 1 - indent.Length - StackIndent.Length);
        if (header) lines.Add(indent + Theme.Dim(string.Join("  ", _columns.Take(n - 1).Select(c => c.Header)).TrimEnd()));
        foreach (var row in _rows)
        {
            lines.Add((indent + string.Join("  ", row.Take(n - 1))).TrimEnd());
            if (row[n - 1].Length > 0)
                lines.AddRange(Text.Wrap(Text.Strip(row[n - 1]), textWidth).Select(l => indent + StackIndent + l));
        }
        return lines;
    }

    private string Line(string[] cells, int[] widths)
    {
        var parts = new string[cells.Length];
        for (int c = 0; c < cells.Length; c++)
        {
            var column = _columns[c];
            string cell = cells[c];
            if (Text.Width(cell) > widths[c])
                cell = column.Path ? Text.TruncateMiddle(Text.Strip(cell), widths[c]) : Text.Truncate(cell, widths[c]);
            bool last = c == cells.Length - 1;
            parts[c] = column.Right ? Text.PadLeft(cell, widths[c]) : last ? cell : Text.PadRight(cell, widths[c]);
        }
        // Empty trailing cells would otherwise leave padding at the end of the line.
        return string.Join("  ", parts).TrimEnd();
    }
}
