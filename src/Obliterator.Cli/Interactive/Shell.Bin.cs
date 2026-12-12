using Obliterator.Cli.Commands;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;
using Obliterator.Core.Trash;

namespace Obliterator.Cli.Interactive;

internal sealed partial class Shell
{
    private void BinScreen()
    {
        int selected = 0;
        while (true)
        {
            var s = _ctx.Store.Settings;
            List<TrashItem> items;
            try { items = _ctx.Bin.GetItems().OrderByDescending(i => i.DeletedAtUtc ?? DateTime.MinValue).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Notice($"{Theme.CrossMark} The {Product.BinName} can't be read: {Text.Safe(ex.Message)}");
                return;
            }
            long bytes = items.Sum(i => Math.Max(0, i.Size));
            // Show as much of the bin as fits above the menu.
            int rows = Math.Max(0, _ui.Height - 20);
            var listing = rows >= 3 || items.Count == 0
                ? TrashCommands.Listing(items, s, _ui.Width, filtered: false, maxRows: rows)
                : [$"  {Format.Count(items.Count, "item")} {Theme.G.Dot} {Format.Bytes(bytes)}"];

            bool any = items.Count > 0;
            var menuItems = new List<MenuItem<string>>
            {
                new("Shred everything", "all", any ? $"{Format.Count(items.Count, "item")} {Theme.G.Dot} {Format.Bytes(bytes)}" : null, any) { Style = l => Theme.Bold(Theme.Bad(l)) },
                new("Choose items to shred", "choose", null, any),
                new("Shred items older than" + Theme.G.Ellipsis, "older", null, any),
                new("Refresh", "refresh"),
                new("Back", "back"),
            };
            var menu = new Menu<string>
            {
                Header = Header($"{Product.BinName}", ["", .. listing]),
                Items = menuItems,
                Selected = selected,
            };
            var choice = menu.Run(_ui);
            selected = menu.Selected;
            _notices.Clear();
            if (choice is null || choice.Value == "back") { _ui.Clear(); return; }
            switch (choice.Value)
            {
                case "all":
                    ShredBin(items);
                    break;
                case "choose":
                    var list = new CheckList<TrashItem>
                    {
                        Header = Header($"Choose what to shred from the {Product.BinName}"),
                        Items = items.Select(i => (
                            Text.Safe(i.OriginalPath is { } p ? SystemInfo.ShortenHome(p) : Path.GetFileName(i.DataPath)),
                            (string?)$"{Format.Bytes(Math.Max(0, i.Size))} {Theme.G.Dot} {(i.DeletedAtUtc is { } d ? Format.Ago(d) : "unknown")}",
                            i)).ToList(),
                        Summary = picked => $"{Format.Count(picked.Count, "item")} selected {Theme.G.Dot} {Format.Bytes(picked.Sum(i => Math.Max(0, i.Size)))}",
                        AcceptHint = "enter shred",
                    };
                    var chosen = list.Run(_ui);
                    _ui.Clear();
                    if (chosen is { Count: > 0 }) ShredBin(chosen);
                    break;
                case "older":
                    if (AskAge("Shred items deleted more than how long ago?", "7d") is { } age)
                    {
                        var old = TrashAutopilot.OlderThan(items, Core.Settings.AppSettings.SpanOf(age.Amount, age.Unit), DateTime.UtcNow).ToList();
                        if (old.Count == 0) Notice(Theme.Dim($"Nothing in the {Product.BinName} is older than {Ages.Format(age.Amount, age.Unit)}."));
                        else ShredBin(old);
                    }
                    break;
            }
            StopIfTerminating();
        }
    }

    /// <summary>Asks for an age such as 7d; null if the user backed out.</summary>
    private (int Amount, Core.Settings.TimeUnitKind Unit)? AskAge(string question, string initial)
    {
        var editor = new LineEditor
        {
            Header = Header(question, "  " + Theme.Dim("A number and a unit: 30m, 12h, 7d or 2w.")),
            Prompt = "Age",
            Initial = initial,
            Validate = text => Ages.TryParse(text, out _, out _, out string error) ? null : error,
            Footer = [Ui.Keys("enter ok", "esc back")],
        };
        string? text = editor.Run(_ui);
        _ui.Clear();
        if (text is null || !Ages.TryParse(text, out int amount, out var unit, out _)) return null;
        return (amount, unit);
    }

    /// <summary>Confirms and shreds bin items with the bin's level, holding the autopilot's lock meanwhile.</summary>
    private void ShredBin(IReadOnlyList<TrashItem> items)
    {
        var s = _ctx.Store.Settings;
        var options = s.ToTrashOptions();
        if (!TrashAutopilot.TryLockRun(_ctx.Store.Directory, out var held))
        {
            Notice($"{Theme.WarnMark} The autopilot is shredding items in the {Product.BinName} right now. Try again when it has finished.");
            return;
        }
        using var runLock = held;
        long bytes = items.Sum(i => Math.Max(0, i.Size));
        var preview = TrashCommands.Preview(items, bytes, options, s.Benchmark, _ui.Width);
        if (s.ConfirmBeforeShred)
        {
            preview.Add("");
            if (!Confirm("Shred permanently? This can't be undone.", preview))
            {
                Notice(Theme.Dim("Nothing was shredded."));
                return;
            }
        }
        else Print(preview);

        var report = Run("Emptying the " + Product.BinName, (sink, ct) => _ctx.Bin.ShredAsync(items, options, sink, ct));
        Shared.Record(_ctx, TrashCommands.Source, options.Method, report);
        Print([.. Shared.Outcome(report, _ui.Width), ""]);
    }

    private void FreeSpaceScreen()
    {
        var drive = DiskCommands.PickDrive(_ui, "Wipe free space on which drive?");
        if (drive is null) return;
        string work = FreeSpaceWiper.WorkFolderFor(drive.Root);
        var preview = DiskCommands.Preview(drive.Root, work, drive.Free, _ctx.Store.Settings.Benchmark, _ui.Width);
        preview.Add("");
        if (!Confirm("Fill the free space now?", preview)) return;

        (long Written, TimeSpan Elapsed, bool Cancelled) result;
        try
        {
            result = Run("Wiping free space on " + Text.Safe(drive.Root.TrimEnd('\\')), (sink, ct) => FreeSpaceWiper.WipeAsync(work, sink, ct));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Print([$"  {Theme.CrossMark} Can't write to {Text.Safe(work)}: {Text.Safe(ex.Message)}", ""]);
            return;
        }
        try
        {
            _ctx.Store.Record(new Core.Settings.ActivityEntry
            {
                WhenUtc = DateTime.UtcNow, Source = DiskCommands.FreeSpaceSource, Method = "Random fill", Seconds = result.Elapsed.TotalSeconds,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Print([.. DiskCommands.FreeSpaceOutcome(result, _ui.Width), ""]);
    }
}
