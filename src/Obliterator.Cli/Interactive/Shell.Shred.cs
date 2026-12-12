using Obliterator.Cli.Commands;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;

namespace Obliterator.Cli.Interactive;

internal sealed partial class Shell
{
    private const int QueuePreview = 6;

    private readonly PathQueue _queue = new();
    private readonly List<string> _pathHistory = new();
    private WipeMethod? _shredLevel; // chosen on the shred screen for this session; null: the saved level
    private string? _browseFrom;

    private void ShredScreen()
    {
        int? selected = null;
        while (true)
        {
            var level = _shredLevel ?? _ctx.Store.Settings.Method;
            var g = Theme.G;
            var info = new List<string>();
            if (_queue.Count == 0) info.Add("  " + Theme.Dim("Nothing queued yet. Browse for files and folders, or type their paths."));
            else
            {
                info.Add("  " + Format.Count(_queue.Count, "item") + " queued");
                foreach (var path in _queue.Items.Take(QueuePreview))
                    info.Add("    " + Theme.Accented(g.Bullet) + " " + Text.TruncateMiddle(Text.Safe(SystemInfo.ShortenHome(path)), Math.Max(10, _ui.Width - 8)));
                if (_queue.Count > QueuePreview) info.Add("    " + Theme.Dim($"{g.Ellipsis} and {_queue.Count - QueuePreview} more"));
            }

            bool any = _queue.Count > 0;
            var items = new List<MenuItem<string>>
            {
                new("Browse for files and folders", "browse", "space marks, d when done"),
                new("Type or paste paths", "type", "tab completes"),
                new(any ? $"Shred {Format.Count(_queue.Count, "item")} now" : "Shred now", "go", null, any) { Style = l => Theme.Bold(Theme.Bad(l)) },
                new("Remove items from the queue", "remove", null, any),
                new("Clear the queue", "clear", null, any),
                new("Level for this shred", "level", $"{level.Level} {g.Dot} {level.LevelName}"),
                new("Back", "back"),
            };
            var menu = new Menu<string>
            {
                Header = Header("Shred files and folders", info.ToArray()),
                Items = items,
                Selected = selected ?? (any ? 2 : 0),
            };
            var choice = menu.Run(_ui);
            selected = menu.Selected;
            _notices.Clear();
            if (choice is null || choice.Value == "back") { _ui.Clear(); return; }
            switch (choice.Value)
            {
                case "browse":
                    if (Browse() && _queue.Count > 0) selected = 2;
                    break;
                case "type":
                    if (TypePaths() && _queue.Count > 0) selected = 2;
                    break;
                case "go":
                    if (ShredQueue(level)) selected = 0;
                    break;
                case "remove":
                    RemoveFromQueue();
                    break;
                case "clear":
                    _queue.Clear();
                    Notice(Theme.Dim("Queue cleared."));
                    selected = 0;
                    break;
                case "level":
                    if (PickLevel("Level for this shred", level.Id, "Just for this session's shredding; set the default under Security level.") is { } chosen)
                        _shredLevel = chosen;
                    break;
            }
            StopIfTerminating();
        }
    }

    /// <summary>Opens the file browser on the queue; Esc there undoes this visit's marks.</summary>
    private bool Browse()
    {
        var before = _queue.Items.ToList();
        var browser = new FileBrowser(_browseFrom, _queue);
        bool done = browser.Run(_ui);
        _ui.Clear();
        _browseFrom = browser.CurrentFolder ?? _browseFrom;
        if (!done)
        {
            _queue.Clear();
            foreach (var path in before) _queue.Add(path, out _);
            return false;
        }
        int added = _queue.Items.Count(p => !before.Contains(p));
        if (added > 0) Notice($"{Theme.CheckMark} Added {Format.Count(added, "item")}.");
        return true;
    }

    private bool TypePaths()
    {
        var editor = new LineEditor
        {
            Header = Header("Type or paste paths",
                "  " + Theme.Dim("Several paths can go on one line, quoted if they contain spaces. Dropping files on the window pastes them.")),
            Prompt = "Path",
            CompletePaths = true,
            History = _pathHistory,
            Footer = [Ui.Keys("tab complete", $"{Theme.G.Up} earlier", "enter add", "esc back")],
        };
        string? line = editor.Run(_ui);
        _ui.Clear();
        if (string.IsNullOrWhiteSpace(line)) return false;

        var paths = PathArgs.ExpandWildcards(PathArgs.SplitInput(line), out var unmatched);
        int added = 0;
        foreach (var raw in paths)
        {
            string full;
            try { full = PathGuard.Normalize(PathArgs.ExpandHome(raw)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                Notice($"{Theme.CrossMark} Not a valid path: {Text.Safe(raw)}");
                continue;
            }
            if (!File.Exists(full) && !Directory.Exists(full) && !IsLink(full))
            {
                Notice($"{Theme.CrossMark} Not found: {Text.Safe(full)}");
                continue;
            }
            switch (_queue.Add(full, out var detail))
            {
                case PathQueue.Result.Added: added++; break;
                case PathQueue.Result.Refused: Notice($"{Theme.CrossMark} {Text.Safe(detail)}"); break;
                case PathQueue.Result.Covered: Notice(Theme.Dim($"Already included in {Text.Safe(SystemInfo.ShortenHome(detail!))}: {Text.Safe(full)}")); break;
            }
        }
        foreach (var pattern in unmatched) Notice($"{Theme.CrossMark} Nothing matches {Text.Safe(pattern)}");
        if (added > 0) Notice($"{Theme.CheckMark} Added {Format.Count(added, "item")}.");
        return added > 0;
    }

    private static bool IsLink(string path)
    {
        try { return new FileInfo(path).LinkTarget is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void RemoveFromQueue()
    {
        var list = new CheckList<string>
        {
            Header = Header("Remove from the queue"),
            Items = _queue.Items.Select(p => (Text.Safe(SystemInfo.ShortenHome(p)), (string?)null, p)).ToList(),
            AcceptHint = "enter remove",
        };
        var picked = list.Run(_ui);
        _ui.Clear();
        if (picked is null || picked.Count == 0) return;
        foreach (var p in picked) _queue.Remove(p);
        Notice(Theme.Dim($"Removed {Format.Count(picked.Count, "item")}."));
    }

    /// <summary>Measures, confirms and shreds the queue; true if the shred ran.</summary>
    private bool ShredQueue(WipeMethod level)
    {
        var s = _ctx.Store.Settings;
        var options = s.ToShredOptions() with { Method = level };
        ShredPlan plan;
        try { plan = Run("Measuring", (_, ct) => Task.FromResult(ShredPlan.Build(_queue.Items, ct))); }
        catch (OperationCanceledException)
        {
            Notice(Theme.Dim("Stopped. Nothing was shredded."));
            return false;
        }
        foreach (var path in plan.Missing)
        {
            _queue.Remove(path);
            Notice($"{Theme.WarnMark} No longer there, removed from the queue: {Text.Safe(path)}");
        }
        foreach (var (path, reason) in plan.Refused)
        {
            _queue.Remove(path);
            Notice($"{Theme.CrossMark} {Text.Safe(reason)}");
        }
        if (plan.Items.Count == 0) return false;

        var preview = plan.Preview(options, s.Benchmark, _ui.Width);
        if (s.ConfirmBeforeShred)
        {
            preview.Add("");
            if (!Confirm("Shred permanently? This can't be undone.", preview))
            {
                Notice(Theme.Dim("Nothing was shredded."));
                return false;
            }
        }
        else Print(preview);

        var report = Run("Shredding", (sink, ct) => new Shredder().ShredAsync(plan.Items.Select(i => i.Path), options, sink, ct));
        Shared.Record(_ctx, ShredCommand.Source, level, report);
        Print([.. Shared.Outcome(report, _ui.Width), ""]);
        // What is left (failed, or not reached before a stop) stays queued for another try.
        _queue.Prune();
        return true;
    }
}
