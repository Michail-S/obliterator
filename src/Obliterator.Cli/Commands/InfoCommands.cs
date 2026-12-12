using System.Globalization;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;

namespace Obliterator.Cli.Commands;

/// <summary>Read-only commands: levels, activity, info and version.</summary>
internal static class InfoCommands
{
    public static CommandSpec Levels { get; } = new()
    {
        Name = "levels",
        Aliases = ["methods"],
        Summary = "List the security levels (erasure methods)",
        Options = [Opt.Json],
        Run = RunLevels,
    };

    public static CommandSpec Activity { get; } = new()
    {
        Name = "activity",
        Summary = "Show recent shredding runs and totals",
        Options = [new("limit", 'n', "How many runs to show (default 15)", "count"), Opt.Json],
        Run = RunActivity,
    };

    public static CommandSpec Info { get; } = new()
    {
        Name = "info",
        Summary = "Show the logo with a summary of this system",
        Run = RunInfo,
    };

    public static CommandSpec Version { get; } = new()
    {
        Name = "version",
        Summary = "Show the version",
        Run = (ctx, _) => { ctx.Line($"{Product.Command} {Product.Version}"); return ExitCodes.Ok; },
    };

    private static int RunLevels(CliContext ctx, ParsedArgs args)
    {
        string current = ctx.Store.Settings.Method.Id, trash = ctx.Store.Settings.TrashMethod.Id;
        if (args.Has("json"))
        {
            Json.Write(ctx.Term.Out, w =>
            {
                w.WriteStartArray();
                foreach (var m in WipeMethods.All)
                {
                    w.WriteStartObject();
                    w.WriteString("id", m.Id);
                    w.WriteNumber("level", m.Level);
                    w.WriteString("levelName", m.LevelName);
                    w.WriteString("name", m.Name);
                    w.WriteNumber("passes", m.PassCount);
                    w.WriteString("description", m.Description);
                    w.WriteString("protects", m.Protects);
                    w.WriteString("equivalent", m.Equivalent);
                    w.WriteBoolean("default", m.Id == current);
                    w.WriteBoolean("trashDefault", m.Id == trash);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
            return ExitCodes.Ok;
        }
        Shared.Print(ctx, LevelTable(current, trash, Shared.Width(ctx)));
        return ExitCodes.Ok;
    }

    public static List<string> LevelTable(string currentId, string trashId, int width)
    {
        var table = new Table().Add("Level").Add("").Add("Method").Add("Id").Add("Passes", right: true).Add("", flex: true);
        foreach (var m in WipeMethods.All)
        {
            var marks = new List<string>();
            if (m.Id == currentId) marks.Add("default");
            if (m.Id == trashId) marks.Add(Product.BinName.ToLowerInvariant());
            table.Row(Services.Levels.Bar(m.Level), m.LevelName, Theme.Fold(m.Name), m.Id,
                m.PassCount.ToString(CultureInfo.InvariantCulture), marks.Count > 0 ? Theme.Accented(string.Join(", ", marks)) : "");
        }
        var lines = table.Render(width);
        lines.Add("");
        lines.Add("  " + Theme.Dim($"Pick one with -m: a level number (1-6), a level name or an id. Level 2 is enough for any hard drive made this century."));
        return lines;
    }

    private static int RunActivity(CliContext ctx, ParsedArgs args)
    {
        int limit = args.Int("limit", 1, 50) ?? 15;
        var log = ctx.Store.Activity;
        if (args.Has("json"))
        {
            Json.Write(ctx.Term.Out, w =>
            {
                w.WriteStartObject();
                w.WriteNumber("totalRuns", log.TotalRuns);
                w.WriteNumber("totalFiles", log.TotalFiles);
                w.WriteNumber("totalBytes", log.TotalBytes);
                w.WriteStartArray("recent");
                foreach (var e in log.Recent.Take(limit))
                {
                    w.WriteStartObject();
                    w.Date("when", e.WhenUtc);
                    w.WriteString("source", e.Source);
                    w.WriteString("method", e.Method);
                    w.WriteNumber("files", e.Files);
                    w.WriteNumber("bytes", e.Bytes);
                    w.WriteNumber("errors", e.Errors);
                    w.WriteNumber("seconds", Math.Round(e.Seconds, 3));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
            return ExitCodes.Ok;
        }
        Shared.Print(ctx, ActivityLines(log, limit, Shared.Width(ctx)));
        return ExitCodes.Ok;
    }

    public static List<string> ActivityLines(Core.Settings.ActivityLog log, int limit, int width)
    {
        var g = Theme.G;
        if (log.TotalRuns == 0) return ["  Nothing shredded yet."];
        var lines = new List<string>
        {
            $"  {Theme.Bold("Total")}  {Format.Count((int)Math.Min(int.MaxValue, log.TotalFiles), "file")} {g.Dot} {Format.Bytes(log.TotalBytes)} {g.Dot} {Format.Count(log.TotalRuns, "run")}",
            "",
        };
        var table = new Table().Add("When").Add("Source", flex: true).Add("Method").Add("Files", right: true).Add("Size", right: true).Add("Took", right: true).Add("");
        foreach (var e in log.Recent.Take(limit))
        {
            table.Row(Format.Ago(e.WhenUtc), Text.Safe(e.Source), Theme.Fold(Text.Safe(e.Method)), e.Files.ToString("N0", CultureInfo.InvariantCulture),
                Format.Bytes(e.Bytes), Format.Duration(TimeSpan.FromSeconds(Math.Max(0, e.Seconds))),
                e.Errors > 0 ? Theme.Bad(Format.Count(e.Errors, "error")) : "");
        }
        lines.AddRange(table.Render(width));
        lines.Add("");
        lines.Add("  " + Theme.Dim("Only counts and sizes are kept, never file names."));
        return lines;
    }

    private static int RunInfo(CliContext ctx, ParsedArgs args)
    {
        var caps = ctx.Term.Caps;
        // Draw for the window when there is one; a pipe gets the full-size banner.
        int width = caps.StdoutIsTerminal ? ctx.Term.Width : 120, height = caps.StdoutIsTerminal ? ctx.Term.Height : 60;
        Shared.Print(ctx, Banner.Render(Banner.Gather(ctx), width, Math.Max(height, 30), caps.Colors, caps.Glyphs));
        return ExitCodes.Ok;
    }
}
