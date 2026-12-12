using System.Globalization;
using System.Text;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;

namespace Obliterator.Cli.UI;

/// <summary>
/// A one-line text field: the usual editing keys (arrows, Home/End, Ctrl+A/E/U/K/W, Ctrl+←/→ by word), history on
/// ↑/↓ and, for paths, Tab completion. Long text scrolls sideways so the cursor stays in view.
/// </summary>
internal sealed class LineEditor
{
    private const int MaxLength = 4096;
    private const int MaxCandidatesShown = 8;

    private readonly StringBuilder _text = new();
    private int _cursor; // UTF-16 index, always on a text-element boundary
    private int _scroll; // display column the visible window starts at
    private int _historyIndex;
    private string _draft = "";
    private List<string> _candidates = new();
    private string? _message;

    public IReadOnlyList<string> Header { get; init; } = [];
    public string Prompt { get; init; } = "";
    public string Initial { get; init; } = "";
    public string Placeholder { get; init; } = "";
    /// <summary>Earlier entries, oldest first. Submitted lines are appended.</summary>
    public List<string>? History { get; init; }
    /// <summary>Tab completes file and folder names.</summary>
    public bool CompletePaths { get; init; }
    /// <summary>Returns an error to show, or null to accept the line.</summary>
    public Func<string, string?>? Validate { get; init; }
    public IReadOnlyList<string> Footer { get; init; } = [];

    /// <summary>Returns the entered text, or null if the user pressed Esc.</summary>
    public string? Run(Ui ui)
    {
        _text.Clear().Append(Initial);
        _cursor = _text.Length;
        _historyIndex = History?.Count ?? 0;
        KeyPress? pending = null;
        while (true)
        {
            if (pending is null) Render(ui);
            var key = pending ?? ui.Read(Ui.Tick * 10);
            pending = null;
            if (!key.IsKey) continue;
            if (key.IsEnter)
            {
                string line = _text.ToString();
                if (Validate?.Invoke(line) is { } error) { _message = error; continue; }
                if (History is not null && line.Trim().Length > 0 && (History.Count == 0 || History[^1] != line)) History.Add(line);
                return line;
            }
            if (key.IsEscape)
            {
                // First Esc closes the completion list, the next one cancels.
                if (_candidates.Count > 0) { _candidates.Clear(); continue; }
                return null;
            }
            Handle(key);
            // Pasted or typed-ahead text arrives as a burst of keys: apply all of it before drawing again.
            for (int burst = 0; burst < MaxLength; burst++)
            {
                var more = ui.Read(TimeSpan.Zero);
                if (!more.IsKey) break;
                if (more.IsEnter || more.IsEscape) { pending = more; break; }
                Handle(more);
            }
        }
    }

    /// <summary>Applies one key; exposed for tests.</summary>
    internal void Handle(KeyPress key)
    {
        _message = null;
        if (!key.Is(ConsoleKey.Tab)) _candidates.Clear();

        if (key.IsText) Insert(key.Char.ToString());
        else if (key.IsBackspace) { if (_cursor > 0) Delete(PreviousBoundary(_cursor), _cursor); }
        else if (key.Is(ConsoleKey.Delete) || key.IsCtrl(ConsoleKey.D)) { if (_cursor < _text.Length) Delete(_cursor, NextBoundary(_cursor)); }
        else if (key.Is(ConsoleKey.LeftArrow) || key.IsCtrl(ConsoleKey.B)) _cursor = PreviousBoundary(_cursor);
        else if (key.Is(ConsoleKey.RightArrow) || key.IsCtrl(ConsoleKey.F)) _cursor = NextBoundary(_cursor);
        else if (key.IsCtrl(ConsoleKey.LeftArrow) || (key.Alt && key.Key == ConsoleKey.B)) _cursor = WordStart(_cursor);
        else if (key.IsCtrl(ConsoleKey.RightArrow) || (key.Alt && key.Key == ConsoleKey.F)) _cursor = WordEnd(_cursor);
        else if (key.Is(ConsoleKey.Home) || key.IsCtrl(ConsoleKey.A)) _cursor = 0;
        else if (key.Is(ConsoleKey.End) || key.IsCtrl(ConsoleKey.E)) _cursor = _text.Length;
        else if (key.IsCtrl(ConsoleKey.U)) Delete(0, _cursor);
        else if (key.IsCtrl(ConsoleKey.K)) Delete(_cursor, _text.Length);
        else if (key.IsCtrl(ConsoleKey.W) || (key.Ctrl && key.Key == ConsoleKey.Backspace)) Delete(WordStart(_cursor), _cursor);
        else if (key.IsUp) Recall(-1);
        else if (key.IsDown) Recall(+1);
        else if (key.Is(ConsoleKey.Tab) && CompletePaths) Complete();
    }

    internal string Text => _text.ToString();
    internal int Cursor => _cursor;
    internal IReadOnlyList<string> Candidates => _candidates;

    private void Insert(string s)
    {
        if (_text.Length + s.Length > MaxLength) return;
        _text.Insert(_cursor, s);
        _cursor += s.Length;
        // A combining mark (or the second half of a surrogate pair) joins the character before it; keep the
        // cursor on a boundary. Checked only for those, since finding boundaries walks the whole line.
        if (Joins(s[0]) && !IsBoundary(_cursor)) _cursor = NextBoundary(_cursor);
    }

    private void Delete(int from, int to)
    {
        if (to <= from) return;
        _text.Remove(from, to - from);
        _cursor = from;
    }

    private void Recall(int direction)
    {
        if (History is null || History.Count == 0) return;
        if (_historyIndex == History.Count) _draft = _text.ToString();
        int next = Math.Clamp(_historyIndex + direction, 0, History.Count);
        if (next == _historyIndex) return;
        _historyIndex = next;
        _text.Clear().Append(next == History.Count ? _draft : History[next]);
        _cursor = _text.Length;
    }

    // ---- text elements -------------------------------------------------------------------------------------

    private List<int> Boundaries()
    {
        var list = new List<int> { 0 };
        string s = _text.ToString();
        int i = 0;
        while (i < s.Length)
        {
            i += Math.Max(1, StringInfo.GetNextTextElementLength(s, i));
            list.Add(Math.Min(i, s.Length));
        }
        return list;
    }

    private bool IsBoundary(int index) => Boundaries().BinarySearch(index) >= 0;

    private int PreviousBoundary(int index)
    {
        var b = Boundaries();
        int pos = b.BinarySearch(index);
        if (pos < 0) pos = ~pos;
        return b[Math.Max(0, pos - 1)];
    }

    private int NextBoundary(int index)
    {
        var b = Boundaries();
        int pos = b.BinarySearch(index);
        pos = pos < 0 ? ~pos : pos + 1;
        return b[Math.Min(b.Count - 1, pos)];
    }

    private static bool Joins(char c) => char.IsLowSurrogate(c) || c == '\u200D' || CharUnicodeInfo.GetUnicodeCategory(c) is
        UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format;

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private int WordStart(int index)
    {
        int i = index;
        while (i > 0 && !IsWordChar(_text[i - 1])) i--;
        while (i > 0 && IsWordChar(_text[i - 1])) i--;
        return IsBoundary(i) ? i : PreviousBoundary(i);
    }

    private int WordEnd(int index)
    {
        int i = index;
        while (i < _text.Length && !IsWordChar(_text[i])) i++;
        while (i < _text.Length && IsWordChar(_text[i])) i++;
        return IsBoundary(i) ? i : NextBoundary(i);
    }

    // ---- completion ----------------------------------------------------------------------------------------

    private void Complete()
    {
        // Completes the path before the cursor; a leading quote (from a pasted or dragged path) is kept.
        string before = _text.ToString(0, _cursor);
        string quote = before.StartsWith('"') || before.StartsWith('\'') ? before[..1] : "";
        string typed = before[quote.Length..];
        var result = PathCompletion.Complete(typed);
        if (result.Completed != typed)
        {
            string replacement = quote + result.Completed;
            _text.Remove(0, _cursor).Insert(0, replacement);
            _cursor = replacement.Length;
        }
        _candidates = result.Completed == typed && result.Candidates.Count > 1 ? result.Candidates : new List<string>();
        if (result.Candidates.Count == 0) _message = "No matches";
    }

    // ---- drawing -------------------------------------------------------------------------------------------

    private void Render(Ui ui)
    {
        var lines = new List<string>(Header);
        if (Header.Count > 0) lines.Add("");

        string prompt = "  " + Theme.Accented(Theme.G.Pointer) + " " + (Prompt.Length > 0 ? Theme.Bold(Prompt) + " " : "");
        int promptWidth = Terminal.Text.Width(prompt);
        int fieldWidth = Math.Max(8, ui.Width - promptWidth - 2);
        var (field, cursorColumn) = Field(fieldWidth);
        int inputLine = lines.Count;
        lines.Add(prompt + field);

        if (_message is not null) lines.Add("    " + Theme.Caution(_message));
        if (_candidates.Count > 0)
        {
            int columnWidth = Math.Min(Math.Max(10, _candidates.Max(c => Terminal.Text.Width(Terminal.Text.Safe(c))) + 2), ui.Width - 4);
            int perLine = Math.Max(1, (ui.Width - 4) / columnWidth);
            var shown = _candidates.Take(MaxCandidatesShown * perLine).ToList();
            for (int i = 0; i < shown.Count; i += perLine)
            {
                var row = shown.Skip(i).Take(perLine).Select(c => Terminal.Text.Fit(Terminal.Text.Safe(c), columnWidth));
                lines.Add("    " + Theme.Dim(string.Concat(row).TrimEnd()));
            }
            if (_candidates.Count > shown.Count) lines.Add("    " + Theme.Dim($"{Theme.G.Ellipsis} {_candidates.Count - shown.Count} more"));
        }
        if (Footer.Count > 0)
        {
            lines.Add("");
            lines.AddRange(Footer);
        }
        ui.Draw(lines, (inputLine, promptWidth + cursorColumn));
    }

    /// <summary>The visible slice of the text and the cursor's column in it.</summary>
    private (string Field, int CursorColumn) Field(int width)
    {
        if (_text.Length == 0)
            return (Placeholder.Length > 0 ? Theme.Dim(Terminal.Text.Truncate(Placeholder, width)) : "", 0);

        // Each text element with the width it shows at; control characters show as '?' so a pasted name can't
        // move the cursor or change colours.
        var cells = new List<(string Shown, int Width, int Start)>();
        string s = _text.ToString();
        for (int i = 0; i < s.Length;)
        {
            int len = Math.Max(1, StringInfo.GetNextTextElementLength(s, i));
            string element = s.Substring(i, Math.Min(len, s.Length - i));
            string shown = Terminal.Text.Safe(element) == element ? element : "?";
            cells.Add((shown, shown == element ? Terminal.Text.Width(element) : 1, i));
            i += len;
        }

        int cursorColumn = 0;
        foreach (var c in cells) { if (c.Start >= _cursor) break; cursorColumn += c.Width; }
        int total = cells.Sum(c => c.Width);
        // Keep a little context on either side of the cursor while scrolling.
        int margin = Math.Min(4, width / 4);
        if (cursorColumn - _scroll > width - 1 - margin) _scroll = cursorColumn - (width - 1 - margin);
        if (cursorColumn - _scroll < margin) _scroll = cursorColumn - margin;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, total + 1 - width));

        var sb = new StringBuilder();
        int column = 0, used = 0;
        foreach (var c in cells)
        {
            if (column < _scroll) { column += c.Width; continue; }
            if (used + c.Width > width) break;
            sb.Append(c.Shown);
            used += c.Width;
            column += c.Width;
        }
        return (sb.ToString(), cursorColumn - _scroll);
    }
}

/// <summary>File-name completion for typed paths.</summary>
internal static class PathCompletion
{
    private const int MaxEntries = 5000;

    public readonly record struct Result(string Completed, List<string> Candidates);

    /// <summary>
    /// Completes the last component of <paramref name="typed"/>: a single match is filled in (folders get a
    /// trailing separator), several are filled in up to their common prefix and returned as candidates.
    /// </summary>
    public static Result Complete(string typed)
    {
        string expanded = PathArgs.ExpandHome(typed);
        int split = Math.Max(expanded.LastIndexOf('/'), OperatingSystem.IsWindows() ? expanded.LastIndexOf('\\') : -1);
        string dirPart = split >= 0 ? expanded[..(split + 1)] : "";
        string prefix = split >= 0 ? expanded[(split + 1)..] : expanded;
        char sep = !OperatingSystem.IsWindows() || (typed.Contains('/') && !typed.Contains('\\')) ? '/' : '\\';
        // "~" and "C:" complete to the folder itself ("C:" alone means the current folder on that drive, which
        // is rarely what anyone wants).
        if (typed == "~" || (OperatingSystem.IsWindows() && split < 0 && prefix.Length == 2 && prefix[1] == ':'))
            return new(typed + sep, new());

        string directory;
        try { directory = Path.GetFullPath(dirPart.Length > 0 ? dirPart : "."); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { return new(typed, new()); }

        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var matches = new List<(string Name, bool IsDirectory)>();
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
            {
                if (!entry.Name.StartsWith(prefix, cmp)) continue;
                // Hidden entries only when asked for with a leading dot, as shells do.
                if (prefix.Length == 0 && entry.Name.StartsWith('.')) continue;
                matches.Add((entry.Name, entry is DirectoryInfo || IsLinkToDirectory(entry)));
                if (matches.Count >= MaxEntries) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return new(typed, new()); }

        if (matches.Count == 0) return new(typed, new());
        matches.Sort((a, b) => string.Compare(a.Name, b.Name, cmp));

        // Rebuild from what was typed (keeping "~" rather than the expanded home) plus the new ending.
        string typedDir = split >= 0 ? typed[..(typed.Length - prefix.Length)] : "";
        if (matches.Count == 1)
        {
            var (name, isDir) = matches[0];
            return new(typedDir + name + (isDir ? sep.ToString() : ""), [name]);
        }
        string common = matches[0].Name;
        foreach (var (name, _) in matches)
        {
            int n = 0;
            while (n < common.Length && n < name.Length && string.Compare(common, n, name, n, 1, cmp) == 0) n++;
            common = common[..n];
        }
        // Keep the user's own spelling when matching case-insensitively and nothing new was found.
        string completed = common.Length > prefix.Length ? typedDir + common : typed;
        return new(completed, matches.Select(m => m.IsDirectory ? m.Name + sep : m.Name).ToList());
    }

    private static bool IsLinkToDirectory(FileSystemInfo entry)
    {
        try { return entry.LinkTarget is not null && Directory.Exists(entry.FullName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
