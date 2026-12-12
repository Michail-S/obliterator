using System.Buffers;
using System.Globalization;
using System.Text;

namespace Obliterator.Cli.Terminal;

/// <summary>Measuring, fitting and sanitising text for a character-cell terminal. Escape sequences take no space.</summary>
internal static class Text
{
    /// <summary>
    /// Makes an untrusted string (a file name, a path from trash metadata, an error message quoting one) safe to
    /// print. Control characters would otherwise reach the terminal as commands (a name containing ESC can move
    /// the cursor, rewrite earlier lines or change the window title), and bidirectional overrides can make one
    /// name look like another. Both are shown as visible escapes instead.
    /// </summary>
    public static string Safe(string? untrusted)
    {
        if (string.IsNullOrEmpty(untrusted)) return "";
        StringBuilder? sb = null;
        Span<char> utf16 = stackalloc char[2];
        int i = 0;
        foreach (var rune in untrusted.EnumerateRunes())
        {
            // A lone surrogate (invalid UTF-16, possible in Windows file names) comes through as U+FFFD; write
            // that rather than pass on text no encoder can represent.
            bool invalid = rune == Rune.ReplacementChar && untrusted[i] != '\uFFFD';
            string? escape = EscapeFor(rune.Value);
            if ((escape is not null || invalid) && sb is null) sb = new StringBuilder(untrusted.Length + 8).Append(untrusted, 0, i);
            if (sb is not null)
            {
                if (escape is not null) sb.Append(escape);
                else sb.Append(utf16[..rune.EncodeToUtf16(utf16)]);
            }
            i += rune.Utf16SequenceLength;
        }
        return sb?.ToString() ?? untrusted;
    }

    private static string? EscapeFor(int c) => c switch
    {
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        0x1B => "\\e",
        < 0x20 or 0x7F or (>= 0x80 and <= 0x9F) => "\\x" + c.ToString("X2", CultureInfo.InvariantCulture),
        // Bidirectional controls, invisible separators and line/paragraph separators.
        0x061C or 0x200B or 0x200E or 0x200F or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069)
            or 0x2028 or 0x2029 or 0x2060 or 0xFEFF => "\\u" + c.ToString("X4", CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>Columns the text occupies, ignoring escape sequences.</summary>
    public static int Width(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        int width = 0;
        int i = 0;
        while (i < s.Length)
        {
            if (s[i] == '\x1b') { i = SkipEscape(s, i); continue; }
            if (Rune.DecodeFromUtf16(s.AsSpan(i), out var rune, out int used) != OperationStatus.Done) used = 1;
            width += Width(rune);
            i += used;
        }
        return width;
    }

    /// <summary>Removes escape sequences.</summary>
    public static string Strip(string s)
    {
        if (s.IndexOf('\x1b') < 0) return s;
        var sb = new StringBuilder(s.Length);
        int i = 0;
        while (i < s.Length)
        {
            if (s[i] == '\x1b') { i = SkipEscape(s, i); continue; }
            sb.Append(s[i++]);
        }
        return sb.ToString();
    }

    /// <summary>Index just past the escape sequence starting at <paramref name="start"/>.</summary>
    private static int SkipEscape(string s, int start)
    {
        int i = start + 1;
        if (i >= s.Length) return i;
        char kind = s[i++];
        if (kind == '[')
        {
            // CSI: parameter and intermediate bytes, then one final byte.
            while (i < s.Length && s[i] is >= (char)0x20 and <= (char)0x3F) i++;
            return Math.Min(s.Length, i + 1);
        }
        if (kind == ']')
        {
            // OSC: ends with BEL or ESC \.
            while (i < s.Length)
            {
                if (s[i] == '\a') return i + 1;
                if (s[i] == '\x1b' && i + 1 < s.Length && s[i + 1] == '\\') return i + 2;
                i++;
            }
            return i;
        }
        return i;
    }

    /// <summary>
    /// Columns one character takes, as terminals draw it (after Markus Kuhn's wcwidth): combining marks take
    /// none, East Asian wide characters and emoji take two.
    /// </summary>
    public static int Width(Rune r)
    {
        int c = r.Value;
        if (c < 0x20 || c is >= 0x7F and < 0xA0) return 0;
        if (c < 0x300) return 1;
        var category = Rune.GetUnicodeCategory(r);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) return 0;
        if (c is >= 0x1160 and <= 0x11FF) return 0; // Hangul medial vowels and final consonants
        return IsWide(c) ? 2 : 1;
    }

    private static readonly (int From, int To)[] WideRanges =
    [
        (0x1100, 0x115F), (0x231A, 0x231B), (0x2329, 0x232A), (0x23E9, 0x23EC), (0x23F0, 0x23F0), (0x23F3, 0x23F3),
        (0x25FD, 0x25FE), (0x2614, 0x2615), (0x2648, 0x2653), (0x267F, 0x267F), (0x2693, 0x2693), (0x26A1, 0x26A1),
        (0x26AA, 0x26AB), (0x26BD, 0x26BE), (0x26C4, 0x26C5), (0x26CE, 0x26CE), (0x26D4, 0x26D4), (0x26EA, 0x26EA),
        (0x26F2, 0x26F3), (0x26F5, 0x26F5), (0x26FA, 0x26FA), (0x26FD, 0x26FD), (0x2705, 0x2705), (0x270A, 0x270B),
        (0x2728, 0x2728), (0x274C, 0x274C), (0x274E, 0x274E), (0x2753, 0x2755), (0x2757, 0x2757), (0x2795, 0x2797),
        (0x27B0, 0x27B0), (0x27BF, 0x27BF), (0x2B1B, 0x2B1C), (0x2B50, 0x2B50), (0x2B55, 0x2B55),
        (0x2E80, 0x303E), (0x3041, 0x33FF), (0x3400, 0x4DBF), (0x4E00, 0x9FFF), (0xA000, 0xA4CF), (0xA960, 0xA97F),
        (0xAC00, 0xD7A3), (0xF900, 0xFAFF), (0xFE10, 0xFE19), (0xFE30, 0xFE6F), (0xFF00, 0xFF60), (0xFFE0, 0xFFE6),
        (0x1F004, 0x1F004), (0x1F0CF, 0x1F0CF), (0x1F18E, 0x1F18E), (0x1F191, 0x1F19A), (0x1F200, 0x1F251),
        (0x1F300, 0x1F64F), (0x1F680, 0x1F6FF), (0x1F7E0, 0x1F7EB), (0x1F900, 0x1F9FF), (0x1FA70, 0x1FAFF),
        (0x20000, 0x2FFFD), (0x30000, 0x3FFFD),
    ];

    private static bool IsWide(int c)
    {
        int lo = 0, hi = WideRanges.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            var (from, to) = WideRanges[mid];
            if (c < from) hi = mid - 1;
            else if (c > to) lo = mid + 1;
            else return true;
        }
        return false;
    }

    /// <summary>
    /// Cuts the text to <paramref name="width"/> columns, ending with an ellipsis when something was cut.
    /// Escape sequences are kept, and styling is reset after a cut so it can't bleed into what follows.
    /// </summary>
    public static string Truncate(string s, int width)
    {
        if (width <= 0) return "";
        if (Width(s) <= width) return s;
        string ellipsis = Theme.G.Ellipsis;
        int ellipsisWidth = Width(ellipsis);
        if (ellipsisWidth > width) ellipsis = "";
        int budget = width - Width(ellipsis);

        var sb = new StringBuilder(s.Length);
        bool styled = false;
        int used = 0, i = 0;
        while (i < s.Length)
        {
            if (s[i] == '\x1b')
            {
                int end = SkipEscape(s, i);
                sb.Append(s, i, end - i);
                styled = true;
                i = end;
                continue;
            }
            if (Rune.DecodeFromUtf16(s.AsSpan(i), out var rune, out int len) != OperationStatus.Done) len = 1;
            int w = Width(rune);
            if (used + w > budget) break;
            sb.Append(s, i, len);
            used += w;
            i += len;
        }
        sb.Append(ellipsis);
        if (styled) sb.Append(Ansi.Reset);
        return sb.ToString();
    }

    /// <summary>Cuts the middle out of a plain string (for paths: the start and the file name stay readable).</summary>
    public static string TruncateMiddle(string plain, int width)
    {
        if (width <= 0) return "";
        if (Width(plain) <= width) return plain;
        string ellipsis = Theme.G.Ellipsis;
        int budget = width - Width(ellipsis);
        if (budget < 2) return Truncate(plain, width);
        int head = budget / 3, tail = budget - head;

        var runes = plain.EnumerateRunes().ToArray();
        var start = new StringBuilder();
        int w = 0;
        int a = 0;
        for (; a < runes.Length && w + Width(runes[a]) <= head; a++) { start.Append(runes[a].ToString()); w += Width(runes[a]); }
        var end = new List<string>();
        w = 0;
        for (int b = runes.Length - 1; b >= a && w + Width(runes[b]) <= tail; b--) { end.Insert(0, runes[b].ToString()); w += Width(runes[b]); }
        return start + ellipsis + string.Concat(end);
    }

    public static string PadRight(string s, int width)
    {
        int w = Width(s);
        return w >= width ? s : s + new string(' ', width - w);
    }

    public static string PadLeft(string s, int width)
    {
        int w = Width(s);
        return w >= width ? s : new string(' ', width - w) + s;
    }

    /// <summary>Truncates or pads to exactly <paramref name="width"/> columns.</summary>
    public static string Fit(string s, int width) => PadRight(Truncate(s, width), width);

    /// <summary>Word-wraps plain text; words longer than a line are broken.</summary>
    public static List<string> Wrap(string plain, int width)
    {
        var lines = new List<string>();
        width = Math.Max(1, width);
        foreach (var paragraph in plain.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = new StringBuilder();
            int lineWidth = 0;
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string rest = word;
                while (rest.Length > 0)
                {
                    int ww = Width(rest);
                    int needed = lineWidth == 0 ? ww : lineWidth + 1 + ww;
                    if (needed <= width)
                    {
                        if (lineWidth > 0) line.Append(' ');
                        line.Append(rest);
                        lineWidth = needed;
                        rest = "";
                    }
                    else if (lineWidth > 0)
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                        lineWidth = 0;
                    }
                    else
                    {
                        // A single word wider than the line: break it.
                        var (head, tail) = SplitAtWidth(rest, width);
                        lines.Add(head);
                        rest = tail;
                    }
                }
            }
            lines.Add(line.ToString());
        }
        return lines;
    }

    private static (string Head, string Tail) SplitAtWidth(string s, int width)
    {
        int w = 0, i = 0;
        foreach (var rune in s.EnumerateRunes())
        {
            int rw = Width(rune);
            if (w + rw > width && i > 0) break;
            w += rw;
            i += rune.Utf16SequenceLength;
        }
        return (s[..i], s[i..]);
    }
}
