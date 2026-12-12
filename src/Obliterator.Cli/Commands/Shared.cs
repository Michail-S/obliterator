using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;

namespace Obliterator.Cli.Commands;

/// <summary>Options several commands share.</summary>
internal static class Opt
{
    public static readonly OptionSpec Method = new("method", 'm', "Security level: 1-6, a level name or a method id (see 'levels')", "level");
    public static readonly OptionSpec Yes = new("yes", 'y', "Go ahead without asking for confirmation");
    public static readonly OptionSpec DryRun = new("dry-run", 'n', "Show what would be shredded, then stop");
    public static readonly OptionSpec Quiet = new("quiet", 'q', "Print nothing but errors");
    public static readonly OptionSpec Json = new("json", null, "Print the result as JSON");
}

/// <summary>Helpers the commands share: levels, confirmation and reporting results.</summary>
internal static class Shared
{
    /// <summary>The level from --method, or the saved one.</summary>
    public static WipeMethod Method(ParsedArgs args, string savedId)
    {
        if (args.Value("method") is not { } text) return WipeMethods.FromId(savedId);
        return Levels.Resolve(text) ?? throw new UsageException($"Unknown security level '{Text.Safe(text)}'. Use {Levels.Accepted}.", args.Command.Name);
    }

    public static bool Quiet(ParsedArgs args) => args.Has("quiet") || args.Has("json");

    /// <summary>
    /// Asks before something irreversible. --yes skips the question; without a terminal to ask on, the answer
    /// is no, so a script never destroys data because nobody was there to say otherwise.
    /// </summary>
    public static bool Confirm(CliContext ctx, ParsedArgs args, string question, IReadOnlyList<string>? context = null)
    {
        if (args.Has("yes")) return true;
        if (ctx.Term.CanPrompt) return Prompts.Confirm(new Ui(ctx.Term), question, context: context);
        var caps = ctx.Term.Caps;
        if (caps.StdinIsTerminal && (caps.StdoutIsTerminal || caps.StderrIsTerminal))
            return PlainConfirm(ctx, question, context);
        ctx.Error("Confirmation needed, but there is no terminal to ask on. Add --yes to go ahead.");
        return false;
    }

    /// <summary>A line-based question for terminals that can't redraw (TERM=dumb, editor shells).</summary>
    private static bool PlainConfirm(CliContext ctx, string question, IReadOnlyList<string>? context)
    {
        var output = ctx.Term.Caps.StdoutIsTerminal ? ctx.Term.Out : ctx.Term.Err;
        foreach (var line in context ?? []) output.WriteLine(line);
        output.Write(question + " [y/N] ");
        output.Flush();
        string? answer;
        try { answer = Console.ReadLine(); }
        catch (IOException) { answer = null; }
        return answer?.Trim().ToLowerInvariant() is "y" or "yes";
    }

    /// <summary>Prints lines where results go: standard output.</summary>
    public static void Print(CliContext ctx, IEnumerable<string> lines)
    {
        foreach (var line in lines) ctx.Term.Out.WriteLine(line);
        ctx.Term.Out.Flush();
    }

    /// <summary>The window width for laying out output: unlimited when output goes to a file or pipe.</summary>
    public static int Width(CliContext ctx) => ctx.Term.Caps.StdoutIsTerminal ? Math.Max(40, ctx.Term.Width) : int.MaxValue;

    /// <summary>The closing lines for a shred, wrapped to <paramref name="width"/>: what was done, then each problem.</summary>
    public static List<string> Outcome(ShredReport r, int width, string noun = "file", int maxIssues = 20)
    {
        var g = Theme.G;
        var lines = new List<string>();
        int done = r.FilesShredded + r.FilesDeletedOnly;
        string what = $"{Format.Count(done, noun)} ({Format.Bytes(r.BytesShredded)})";
        if (r.Cancelled)
        {
            string shredded = done == 0 ? "Nothing was shredded" : $"{what} shredded";
            lines.AddRange(Ui.Status(Theme.WarnMark, $"Stopped after {Format.Duration(r.Elapsed)}. {shredded}; the rest was left in place (the file in progress may be partly overwritten).", width));
        }
        else if (r.ErrorCount == 0)
            lines.AddRange(Ui.Status(Theme.CheckMark, $"Shredded {what} in {Format.Duration(r.Elapsed)}.", width));
        else
            lines.AddRange(Ui.Status(Theme.CrossMark, $"Finished with {Format.Count(r.ErrorCount, "error")}. {what} shredded.", width));
        if (r.FilesDeletedOnly > 0)
            lines.AddRange(Ui.Status("", $"{Format.Count(r.FilesDeletedOnly, "item")} (links or empty files) only needed deleting.", width, "   ", Theme.Dim));

        var issues = r.Issues;
        foreach (var issue in issues.Take(maxIssues))
        {
            string mark = issue.Kind == IssueKind.Error ? Theme.CrossMark : Theme.WarnMark;
            lines.AddRange(Ui.Status(mark, $"{Text.Safe(SystemInfo.ShortenHome(issue.Path))}: {Text.Safe(issue.Message)}", width, "    "));
        }
        if (issues.Count > maxIssues) lines.Add("    " + Theme.Dim($"{g.Ellipsis} and {issues.Count - maxIssues} more (use --json for the full list)"));
        return lines;
    }

    public static int ExitCode(ShredReport r) => r.Cancelled ? ExitCodes.Interrupted : r.ErrorCount > 0 ? ExitCodes.Failed : ExitCodes.Ok;

    /// <summary>Saves a run in the activity log; a failure to save is not worth failing the command over.</summary>
    public static void Record(CliContext ctx, string source, WipeMethod method, ShredReport report)
    {
        if (report.FilesShredded + report.FilesDeletedOnly + report.ErrorCount == 0) return;
        try { ctx.Record(source, method.Name, report); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
