using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;
using Obliterator.Core.Trash;

namespace Obliterator.Cli.Commands;

internal static class TrashCommands
{
    public static string Source => Product.BinName + " (command line)";

    private static readonly OptionSpec OlderThan = new("older-than", null, "Only items deleted at least this long ago (30m, 12h, 7d, 2w)", "age");

    public static CommandSpec List { get; } = new()
    {
        Name = "trash list",
        Aliases = ["trash"],
        Summary = $"Show what's in the {Product.BinName}",
        Options = [OlderThan, Opt.Json],
        Examples = ["obliterator-cli trash", "obliterator-cli trash list --older-than 30d"],
        Run = RunList,
    };

    public static CommandSpec Empty { get; } = new()
    {
        Name = "trash empty",
        Summary = $"Shred everything in the {Product.BinName}",
        Description = $"Shreds the items in the {Product.BinName} with the bin's security level (see 'config get trash-method'), " +
                      "so they can't be recovered, then removes their records. With --older-than, only items deleted at least that long ago.",
        Options = [OlderThan, Opt.Method, Opt.DryRun, Opt.Yes, Opt.Quiet, Opt.Json],
        Examples = ["obliterator-cli trash empty", "obliterator-cli trash empty --older-than 7d --yes"],
        Run = RunEmpty,
    };

    private static List<TrashItem> Items(CliContext ctx, ParsedArgs args)
    {
        var items = ctx.Bin.GetItems().AsEnumerable();
        if (args.Value("older-than") is { } age)
        {
            if (!Ages.TryParse(age, out int amount, out var unit, out string error)) throw new UsageException(error, args.Command.Name);
            items = TrashAutopilot.OlderThan(items, Core.Settings.AppSettings.SpanOf(amount, unit), DateTime.UtcNow);
        }
        return items.OrderByDescending(i => i.DeletedAtUtc ?? DateTime.MinValue).ToList();
    }

    private static int RunList(CliContext ctx, ParsedArgs args)
    {
        var items = Items(ctx, args);
        if (args.Has("json"))
        {
            Json.Write(ctx.Term.Out, w =>
            {
                w.WriteStartObject();
                w.WriteNumber("count", items.Count);
                w.WriteNumber("bytes", items.Sum(i => Math.Max(0, i.Size)));
                w.WriteStartArray("items");
                foreach (var i in items)
                {
                    w.WriteStartObject();
                    w.WriteString("originalPath", i.OriginalPath);
                    w.Date("deleted", i.DeletedAtUtc);
                    w.WriteNumber("bytes", Math.Max(0, i.Size));
                    w.WriteString("dataPath", i.DataPath);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
            return ExitCodes.Ok;
        }

        Shared.Print(ctx, Listing(items, ctx.Store.Settings, Shared.Width(ctx), args.Has("older-than")));
        return ExitCodes.Ok;
    }

    /// <summary>The bin as a table with a summary line; shared with the shell.</summary>
    public static List<string> Listing(IReadOnlyList<TrashItem> items, Core.Settings.AppSettings settings, int width, bool filtered, int? maxRows = null)
    {
        var g = Theme.G;
        var lines = new List<string>();
        if (items.Count == 0)
        {
            lines.Add("  " + (filtered ? "Nothing in the " + Product.BinName + " is that old." : "The " + Product.BinName + " is empty."));
            lines.Add("  " + Theme.Dim("Autopilot: " + Policy.Describe(settings)));
            return lines;
        }
        var table = new Table().Add("Deleted").Add("Size", right: true).Add("Original location", flex: true, path: true);
        foreach (var item in items.Take(maxRows ?? int.MaxValue))
        {
            string when = item.DeletedAtUtc is { } d ? Format.Ago(d) : "unknown";
            string where = item.OriginalPath is { } p ? Text.Safe(SystemInfo.ShortenHome(p)) : Theme.Dim(Text.Safe(Path.GetFileName(item.DataPath)));
            table.Row(when, Format.Bytes(Math.Max(0, item.Size)), where);
        }
        lines.AddRange(table.Render(width));
        if (maxRows is { } max && items.Count > max) lines.Add("  " + Theme.Dim($"{g.Ellipsis} and {items.Count - max} more"));
        lines.Add("");
        lines.Add($"  {Format.Count(items.Count, "item")} {g.Dot} {Format.Bytes(items.Sum(i => Math.Max(0, i.Size)))}" +
                  Theme.Dim($"   autopilot: {Policy.Short(settings)}"));
        return lines;
    }

    private static int RunEmpty(CliContext ctx, ParsedArgs args)
    {
        var s = ctx.Store.Settings;
        var method = Shared.Method(args, s.TrashMethodId);
        var options = s.ToTrashOptions() with { Method = method };
        bool quiet = Shared.Quiet(args), json = args.Has("json");

        // The desktop app's autopilot (or an 'autopilot run' service) may be emptying the bin right now; working
        // on the same items at once would only produce errors.
        if (!TrashAutopilot.TryLockRun(ctx.Store.Directory, out var held))
        {
            ctx.Error($"The autopilot is shredding items in the {Product.BinName} right now. Try again when it has finished.");
            return ExitCodes.Failed;
        }
        using var runLock = held;

        var items = Items(ctx, args);
        long bytes = items.Sum(i => Math.Max(0, i.Size));
        if (items.Count == 0)
        {
            if (json) Json.Write(ctx.Term.Out, w => Json.Report(w, new ShredReport(), method.Id));
            else if (!quiet) ctx.Line(args.Has("older-than") ? $"  Nothing in the {Product.BinName} is that old." : $"  The {Product.BinName} is already empty.");
            return ExitCodes.Ok;
        }

        var preview = Preview(items, bytes, options, s.Benchmark, ctx.Term.Width);
        if (args.Has("dry-run"))
        {
            if (json)
            {
                Json.Write(ctx.Term.Out, w =>
                {
                    w.WriteStartObject();
                    w.WriteBoolean("dryRun", true);
                    w.WriteString("method", method.Id);
                    w.WriteNumber("count", items.Count);
                    w.WriteNumber("bytes", bytes);
                    w.WriteEndObject();
                });
            }
            else if (!args.Has("quiet"))
            {
                Shared.Print(ctx, preview);
                ctx.Line();
                ctx.Line("  Dry run: nothing was changed.");
            }
            return ExitCodes.Ok;
        }

        if (!quiet && !args.Has("yes")) preview.Add("");
        if (!Shared.Confirm(ctx, args, "Shred them permanently? This can't be undone.", quiet || args.Has("yes") ? null : preview))
            return ExitCodes.NotConfirmed;

        var report = Operation.Run(ctx, "Emptying the " + Product.BinName, (sink, ct) => ctx.Bin.ShredAsync(items, options, sink, ct),
            new Operation.Options { Quiet = quiet });
        Shared.Record(ctx, Source, method, report);

        if (json) Json.Write(ctx.Term.Out, w => Json.Report(w, report, method.Id));
        else if (!quiet) Shared.Print(ctx, Shared.Outcome(report, Shared.Width(ctx)));
        else if (!report.Success) foreach (var line in Shared.Outcome(report, Shared.Width(ctx))) ctx.Term.Err.WriteLine(line);
        return Shared.ExitCode(report);
    }

    public static List<string> Preview(IReadOnlyList<TrashItem> items, long bytes, ShredOptions options, EngineBenchmark? bench, int width)
    {
        var g = Theme.G;
        var lines = new List<string>
        {
            "  " + Theme.Title($"Shred {Format.Count(items.Count, "item")} in the {Product.BinName}") + Theme.Dim($"  {Format.Bytes(bytes)}"),
        };
        foreach (var item in items.Take(8))
        {
            string name = item.OriginalPath is { } p ? SystemInfo.ShortenHome(p) : Path.GetFileName(item.DataPath);
            lines.Add("    " + Text.TruncateMiddle(Text.Safe(name), Math.Max(10, width - 6)));
        }
        if (items.Count > 8) lines.Add("    " + Theme.Dim($"{g.Ellipsis} and {items.Count - 8} more"));
        lines.Add("");
        var m = options.Method;
        lines.Add("  " + Theme.Bold("Level".PadRight(7)) + $"{m.Level} {g.Dot} {m.LevelName} " + Theme.Dim($"({m.Name}, {Format.Count(WipeMethods.PassCountFor(m, options.ZeroFinish), "pass", "passes")})"));
        if (Levels.Estimate(bytes, m, options.ZeroFinish, options.Verify, bench) is { } time)
            lines.Add("  " + Theme.Bold("Time".PadRight(7)) + time);
        return lines;
    }
}
