using System.Globalization;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Core;

namespace Obliterator.Cli.UI;

/// <summary>
/// A keyboard file browser for choosing what to shred. Folders open with Enter or →, ← goes up, space marks.
/// Marks survive moving between folders, so items from several places can be gathered in one go. Protected
/// locations (drive roots, system and profile folders) can't be marked.
/// </summary>
internal sealed class FileBrowser
{
    private const int MaxEntries = 50_000;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private enum Kind { Parent, Drive, Directory, File }

    private sealed record Entry(string Name, string Path, Kind Kind, long Size, DateTime Modified, bool Hidden, string? LinkTarget);

    private readonly PathQueue _marks;
    private List<Entry> _all = new();
    private List<Entry> _view = new();
    private string? _directory; // null: the list of drives (Windows)
    private int _selected;
    private bool _showHidden;
    private string _filter = "";
    private bool _filtering;
    private bool _truncated;
    private string? _message;
    private bool _messageIsError;

    /// <summary>Browses from <paramref name="start"/>, marking into <paramref name="marks"/> (which the caller keeps).</summary>
    public FileBrowser(string? start, PathQueue marks)
    {
        _marks = marks;
        _directory = StartFolder(start);
    }

    /// <summary>The folder being shown; null for the list of drives.</summary>
    public string? CurrentFolder => _directory;

    /// <summary>
    /// True when the user is done, false if they cancelled. Marks are made in the queue directly, so a cancel
    /// keeps what was marked so far: the caller decides whether to undo it.
    /// </summary>
    public bool Run(Ui ui)
    {
        Load(select: null);
        while (true)
        {
            ui.Draw(Lines(ui));
            var key = ui.Read(Ui.Tick * 10);
            if (!key.IsKey) continue;
            if (Handle(key, ui) is { } done) return done;
        }
    }

    /// <summary>Applies one key: true when done, false when cancelled, null to carry on.</summary>
    internal bool? Handle(KeyPress key, Ui ui)
    {
        _message = null;
        if (_filtering)
        {
            if (key.IsEscape) { _filtering = false; SetFilter(""); }
            else if (key.IsEnter || key.IsUp || key.IsDown) { _filtering = false; if (!key.IsEnter) Move(key.IsUp ? -1 : 1); }
            else if (key.IsBackspace) { if (_filter.Length > 0) SetFilter(_filter[..^1]); else _filtering = false; }
            else if (key.IsText) SetFilter(_filter + key.Char);
            return null;
        }

        var current = _view.Count > 0 ? _view[_selected] : null;
        if (key.IsUp || key.IsChar('k')) Move(-1);
        else if (key.IsDown || key.IsChar('j')) Move(+1);
        else if (key.Is(ConsoleKey.PageUp)) Move(-Page(ui));
        else if (key.Is(ConsoleKey.PageDown)) Move(+Page(ui));
        else if (key.Is(ConsoleKey.Home) || key.IsChar('g')) _selected = 0;
        else if (key.Is(ConsoleKey.End) || key.IsChar('G')) _selected = Math.Max(0, _view.Count - 1);
        else if (key.IsEnter || key.Is(ConsoleKey.RightArrow) || key.IsChar('l'))
        {
            if (current is null) return null;
            if (current.Kind == Kind.Parent) GoUp();
            else if (current.Kind is Kind.Directory or Kind.Drive) Open(current.Path);
            else if (key.IsEnter) { Toggle(current); Move(+1); }
        }
        else if (key.Is(ConsoleKey.LeftArrow) || key.IsChar('h') || key.IsBackspace) GoUp();
        else if (key.IsChar(' ') || key.Is(ConsoleKey.Insert))
        {
            if (current is { Kind: Kind.Directory or Kind.File }) { Toggle(current); Move(+1); }
        }
        else if (key.IsChar('a')) ToggleAll();
        else if (key.IsChar('.')) { _showHidden = !_showHidden; Load(select: current?.Path); Note(_showHidden ? "Showing hidden items" : "Hiding hidden items"); }
        else if (key.IsChar('/')) { _filtering = true; }
        else if (key.IsChar('~')) Open(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        else if (key.IsChar('r') || key.IsCtrl(ConsoleKey.R)) { Load(select: current?.Path); Note("Refreshed"); }
        else if (key.IsCtrl(ConsoleKey.L) || key.IsChar(':')) GoTo(ui);
        else if (key.IsChar('d') || key.Is(ConsoleKey.Tab)) return true;
        else if (key.IsEscape || key.IsChar('q'))
        {
            if (_filter.Length > 0) { SetFilter(""); return null; }
            return false;
        }
        return null;
    }

    // ---- navigation ----------------------------------------------------------------------------------------

    private static string? StartFolder(string? start)
    {
        foreach (var candidate in new[] { start, Environment.CurrentDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) })
        {
            if (string.IsNullOrEmpty(candidate)) continue;
            try
            {
                string full = Path.GetFullPath(PathArgs.ExpandHome(candidate));
                if (Directory.Exists(full)) return full;
                if (Path.GetDirectoryName(full) is { } parent && Directory.Exists(parent)) return parent;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) { }
        }
        return OperatingSystem.IsWindows() ? null : "/";
    }

    private void Open(string path)
    {
        string? previous = _directory;
        _directory = path;
        if (!Load(select: null))
        {
            _directory = previous;
            Load(select: path);
        }
        else SetFilter("", keepSelection: false);
    }

    private void GoUp()
    {
        if (_directory is null) return;
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_directory));
        // At a drive root, Windows goes up to the list of drives; "/" has nowhere further to go.
        if (parent is null && !OperatingSystem.IsWindows()) return;
        if (parent is null && _directory.StartsWith(@"\\", StringComparison.Ordinal)) return; // a network share's root
        string left = _directory;
        _directory = parent;
        if (!Load(select: left)) { _directory = left; Load(select: null); }
        SetFilter("", keepSelection: true);
    }

    private void GoTo(Ui ui)
    {
        var editor = new LineEditor
        {
            Header = [Theme.Title("Go to folder")],
            Prompt = "Path",
            Initial = _directory is null ? "" : SystemInfo.ShortenHome(_directory) + Path.DirectorySeparatorChar,
            CompletePaths = true,
            Footer = [Ui.Keys("tab complete", "enter go", "esc cancel")],
        };
        string? typed = editor.Run(ui);
        if (string.IsNullOrWhiteSpace(typed)) return;
        string path;
        try { path = Path.GetFullPath(PathArgs.ExpandHome(PathArgs.Unquote(typed.Trim()))); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            Error("That isn't a valid path.");
            return;
        }
        if (Directory.Exists(path)) Open(path);
        else if (File.Exists(path) && Path.GetDirectoryName(path) is { } parent)
        {
            Open(parent);
            _selected = Math.Max(0, _view.FindIndex(e => PathComparer.Equals(e.Path, path)));
        }
        else Error("No such folder: " + Text.Safe(path));
    }

    private void Move(int delta) => _selected = Math.Clamp(_selected + delta, 0, Math.Max(0, _view.Count - 1));

    private static int Page(Ui ui) => Math.Max(1, ui.Room(8) - 1);

    // ---- marking -------------------------------------------------------------------------------------------

    private void Toggle(Entry entry)
    {
        if (_marks.Remove(entry.Path)) return;
        switch (_marks.Add(entry.Path, out var detail))
        {
            case PathQueue.Result.Refused: Error(Text.Safe(detail)); break;
            case PathQueue.Result.Covered: Note("Already included: " + Text.Safe(Path.GetFileName(detail)) + " is marked"); break;
        }
    }

    private void ToggleAll()
    {
        var candidates = _view.Where(e => e.Kind is Kind.Directory or Kind.File).ToList();
        if (candidates.Count == 0) return;
        if (candidates.All(e => _marks.Contains(e.Path)))
        {
            foreach (var e in candidates) _marks.Remove(e.Path);
            Note("Unmarked everything here");
            return;
        }
        int refused = candidates.Count(e => _marks.Add(e.Path, out _) is PathQueue.Result.Refused or PathQueue.Result.Covered);
        if (refused > 0) Error($"{Format.Count(refused, "item")} can't be marked (protected or already included)");
        else Note($"Marked {Format.Count(candidates.Count, "item")}");
    }

    // ---- listing -------------------------------------------------------------------------------------------

    /// <summary>Reads the current folder; false (with a message) if it can't be opened.</summary>
    private bool Load(string? select)
    {
        try
        {
            _all = _directory is null ? Drives() : List(_directory, out _truncated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            Error(ex is UnauthorizedAccessException ? "Access denied: " + Text.Safe(_directory) : "Can't open " + Text.Safe(_directory) + ": " + Text.Safe(ex.Message));
            return false;
        }
        ApplyView(select);
        return true;
    }

    private List<Entry> List(string directory, out bool truncated)
    {
        var entries = new List<Entry>();
        truncated = false;
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("The folder no longer exists.");
        // Probe first so an unreadable folder fails here, not halfway through.
        using (var probe = Directory.EnumerateFileSystemEntries(directory).GetEnumerator()) probe.MoveNext();

        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false, ReturnSpecialDirectories = false };
        foreach (var info in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
        {
            if (entries.Count >= MaxEntries) { truncated = true; break; }
            try
            {
                string? link = info.LinkTarget;
                bool hidden = info.Name.StartsWith('.') || (OperatingSystem.IsWindows() && (info.Attributes & FileAttributes.Hidden) != 0);
                // A link to a folder opens like a folder, but marking it shreds only the link.
                bool isDir = info is DirectoryInfo;
                long size = info is FileInfo f && link is null ? f.Length : 0;
                entries.Add(new Entry(info.Name, info.FullName, isDir ? Kind.Directory : Kind.File, size, info.LastWriteTime, hidden, link));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        entries.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name) is var c && c != 0 ? c : string.CompareOrdinal(a.Name, b.Name));

        bool hasParent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory)) is not null
                         || (OperatingSystem.IsWindows() && !directory.StartsWith(@"\\", StringComparison.Ordinal));
        if (hasParent) entries.Insert(0, new Entry("..", "", Kind.Parent, 0, default, false, null));
        return entries;
    }

    private static List<Entry> Drives()
    {
        var list = new List<Entry>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                // Only local drives are asked for details; a dead network drive can block for a long time.
                string name = d.Name.TrimEnd('\\');
                if (d.DriveType is (DriveType.Fixed or DriveType.Removable) && d.IsReady)
                {
                    string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? (d.DriveType == DriveType.Removable ? "Removable" : "Local Disk") : d.VolumeLabel;
                    list.Add(new Entry($"{name}  {label}", d.RootDirectory.FullName, Kind.Drive, d.AvailableFreeSpace, default, false, null));
                }
                else if (d.DriveType == DriveType.Network) list.Add(new Entry($"{name}  Network drive", d.Name, Kind.Drive, -1, default, false, null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    private void SetFilter(string filter, bool keepSelection = true)
    {
        string? select = keepSelection && _view.Count > 0 ? _view[_selected].Path : null;
        _filter = filter;
        ApplyView(select);
    }

    private void ApplyView(string? select)
    {
        _view = _all.Where(e => e.Kind == Kind.Parent || ((_showHidden || !e.Hidden) && (_filter.Length == 0 || e.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase)))).ToList();
        int index = select is null ? -1 : _view.FindIndex(e => e.Kind != Kind.Parent && PathComparer.Equals(Path.TrimEndingDirectorySeparator(e.Path), Path.TrimEndingDirectorySeparator(select)));
        // Land on the first real entry rather than "..", which is rarely what's wanted next.
        _selected = index >= 0 ? index : _view.Count > 1 && _view[0].Kind == Kind.Parent ? 1 : 0;
    }

    private void Note(string message) { _message = message; _messageIsError = false; }

    private void Error(string message) { _message = message; _messageIsError = true; }

    // ---- drawing -------------------------------------------------------------------------------------------

    internal List<string> Lines(Ui ui)
    {
        var g = Theme.G;
        int width = ui.Width;
        var lines = new List<string>();
        string where = _directory is null ? "This PC" : SystemInfo.ShortenHome(_directory);
        lines.Add("  " + Theme.Title("Choose what to shred") + "  " + Theme.Dim(Text.TruncateMiddle(Text.Safe(where), Math.Max(10, width - 26))));
        string marks = _marks.Count == 0 ? Theme.Dim("nothing marked") : Theme.Accented(Format.Count(_marks.Count, "item") + " marked");
        string extra = (_showHidden ? "  " + Theme.Dim("hidden shown") : "")
                       + (_filter.Length > 0 || _filtering ? "  " + Theme.Dim("filter: ") + Text.Safe(_filter) + (_filtering ? Theme.Accented("_") : "") : "");
        lines.Add("  " + marks + extra);
        lines.Add("");

        bool showDate = width >= 72 && _directory is not null;
        int sizeWidth = _directory is null ? 12 : 9, dateWidth = showDate ? 16 : 0;
        int nameWidth = Math.Max(10, width - 1 - 2 - Text.Width(g.Pointer) - 1 - Text.Width(g.Marked) - 1 - 2 - sizeWidth - (showDate ? 2 + dateWidth : 0));

        var footer = _filtering
            ? Ui.KeyLines(width, "type to filter", "enter keep", "esc clear")
            : Ui.KeyLines(width, "space mark", "enter open", g.Left + " up", "/ filter", ". hidden", ": go to", "d done", "esc cancel");
        int room = ui.Room(lines.Count + 3 + footer.Count);
        int first = 0, count = _view.Count;
        if (count > room)
        {
            count = Math.Max(1, room - 2);
            first = Math.Clamp(_selected - count / 2, 0, _view.Count - count);
        }
        if (_view.Count == 0) lines.Add("    " + Theme.Dim(_filter.Length > 0 ? "No names match the filter" : "This folder is empty"));
        if (first > 0) lines.Add("    " + Theme.Dim($"{g.Up} {first} more"));
        for (int i = first; i < first + count; i++) lines.Add(Row(_view[i], i == _selected, nameWidth, sizeWidth, dateWidth));
        int after = _view.Count - first - count;
        if (after > 0) lines.Add("    " + Theme.Dim($"{g.Down} {after} more"));
        if (_truncated) lines.Add("    " + Theme.Caution($"Showing the first {MaxEntries:N0} items; use / to filter or go to a subfolder"));

        lines.Add(_message is null ? "" : "  " + (_messageIsError ? Theme.Caution(_message) : Theme.Dim(_message)));
        lines.AddRange(footer);
        return lines;
    }

    private string Row(Entry e, bool selected, int nameWidth, int sizeWidth, int dateWidth)
    {
        var g = Theme.G;
        string pointer = selected ? Theme.Accented(g.Pointer) : new string(' ', Text.Width(g.Pointer));
        bool markable = e.Kind is Kind.Directory or Kind.File;
        bool marked = markable && _marks.Contains(e.Path);
        string box = !markable ? new string(' ', Text.Width(g.Marked)) : marked ? Theme.Accented(g.Marked) : Theme.Dim(g.Unmarked);

        string name = e.Kind switch
        {
            Kind.Parent => "..",
            Kind.Directory => Text.Safe(e.Name) + Path.DirectorySeparatorChar,
            _ => Text.Safe(e.Name),
        };
        if (e.LinkTarget is not null) name += " " + g.Arrow + " " + Text.Safe(e.LinkTarget);
        name = Text.Fit(name, nameWidth);
        name = e.Kind is Kind.Directory or Kind.Parent or Kind.Drive ? Theme.Accented(name) : name;
        if (e.Hidden) name = Theme.Dim(name);
        if (selected) name = Theme.Bold(name);
        if (marked) name = Theme.Underline(name);

        string size = e.Kind switch
        {
            Kind.File when e.LinkTarget is null => Format.Bytes(e.Size),
            Kind.Drive when e.Size >= 0 => Format.Bytes(e.Size) + " free",
            _ => "",
        };
        if (e.Kind == Kind.Drive) size = Theme.Dim(size);
        string row = $"  {pointer} {box} {name}  {Text.PadLeft(size, sizeWidth)}";
        if (dateWidth > 0 && e.Kind != Kind.Parent)
            row += "  " + Theme.Dim(e.Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        return row;
    }
}
