using System.Text;

namespace Obliterator.Cli.Services;

/// <summary>Paths as they arrive from a command line or are typed and pasted into a prompt.</summary>
internal static class PathArgs
{
    private static readonly EnumerationOptions WildcardOptions = new()
    {
        MatchType = MatchType.Simple,
        MatchCasing = MatchCasing.CaseInsensitive,
        AttributesToSkip = 0,
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
    };

    /// <summary>
    /// Expands "*" and "?" in the last part of each path on Windows, whose shells pass them through unexpanded
    /// (they can't occur in Windows file names, so there's no ambiguity). Folders in the middle of a path are
    /// never expanded. Patterns that match nothing are returned in <paramref name="unmatched"/>.
    /// </summary>
    public static List<string> ExpandWildcards(IEnumerable<string> args, out List<string> unmatched)
    {
        var result = new List<string>();
        unmatched = new List<string>();
        foreach (var arg in args)
        {
            if (!OperatingSystem.IsWindows() || arg.IndexOfAny(['*', '?']) < 0)
            {
                result.Add(arg);
                continue;
            }
            string pattern = Path.GetFileName(arg);
            string dir = Path.GetDirectoryName(arg) is { Length: > 0 } d ? d : ".";
            if (pattern.Length == 0 || dir.IndexOfAny(['*', '?']) >= 0) { unmatched.Add(arg); continue; }
            List<string> matches;
            try
            {
                matches = Directory.EnumerateFileSystemEntries(dir, pattern, WildcardOptions)
                    .Order(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { matches = []; }
            if (matches.Count == 0) unmatched.Add(arg);
            result.AddRange(matches);
        }
        return result;
    }

    /// <summary>Expands a leading "~" to the home folder.</summary>
    public static string ExpandHome(string path)
    {
        if (path.Length == 0 || path[0] != '~') return path;
        if (path.Length > 1 && path[1] != '/' && path[1] != Path.DirectorySeparatorChar) return path; // "~user" isn't supported
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.Length == 1 ? home : Path.Join(home, path[2..]);
    }

    /// <summary>
    /// Splits what was typed or pasted into a prompt into paths. The whole line is one path when it exists
    /// (so "C:\My Files\a.txt" needs no quotes); otherwise it is split into shell-style words, which is how
    /// file managers and terminals paste several dropped files: quoted with "…" or '…', and on Linux with
    /// backslash escapes. A file manager's file:// URI is accepted too.
    /// </summary>
    public static List<string> SplitInput(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.Length == 0) return [];
        string whole = ExpandHome(FromUri(Unquote(trimmed)));
        if (File.Exists(whole) || Directory.Exists(whole)) return [whole];

        var words = new List<string>();
        var current = new StringBuilder();
        bool inWord = false;
        char quote = '\0';
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                else current.Append(c);
                continue;
            }
            if (c is '"' or '\'') { quote = c; inWord = true; continue; }
            if (c == '\\' && !OperatingSystem.IsWindows() && i + 1 < trimmed.Length) { current.Append(trimmed[++i]); inWord = true; continue; }
            if (char.IsWhiteSpace(c))
            {
                if (inWord) { words.Add(current.ToString()); current.Clear(); inWord = false; }
                continue;
            }
            current.Append(c);
            inWord = true;
        }
        if (inWord) words.Add(current.ToString());
        return words.Select(w => ExpandHome(FromUri(w))).Where(w => w.Length > 0).ToList();
    }

    /// <summary>Removes one pair of matching quotes around the whole string.</summary>
    public static string Unquote(string s)
    {
        s = s.Trim();
        return s.Length >= 2 && s[0] is '"' or '\'' && s[^1] == s[0] ? s[1..^1] : s;
    }

    private static string FromUri(string s)
    {
        if (!s.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return s;
        return Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : s;
    }
}
