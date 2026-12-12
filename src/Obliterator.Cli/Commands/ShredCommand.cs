using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;

namespace Obliterator.Cli.Commands;

internal static class ShredCommand
{
    public const string Source = "Command line";

    public static CommandSpec Spec { get; } = new()
    {
        Name = "shred",
        Summary = "Overwrite files and folders, then delete them",
        Arguments = "<path>...",
        MinArgs = 1,
        MaxArgs = int.MaxValue,
        Description = "Overwrites each file with the chosen security level, renames it to hide its name, and deletes it. " +
                      "Folders are shredded with everything in them. Links are removed without touching what they point to. " +
                      "Drive roots, system folders and your home folder itself are always refused.",
        Options =
        [
            Opt.Method,
            new("verify", null, "Read the last pass back to check it (default: on)"),
            new("no-verify", null, "Skip the read-back check"),
            new("zero-finish", null, "Finish with a pass of zeros, so the drive looks blank"),
            new("no-zero-finish", null, "Don't add the zeros pass"),
            new("rename-passes", null, "How many times to rename each item before deleting it (0-35)", "n"),
            new("skip-missing", null, "Warn about paths that don't exist instead of stopping"),
            Opt.DryRun, Opt.Yes, Opt.Quiet, Opt.Json,
        ],
        Examples =
        [
            "obliterator-cli shred secret.pdf",
            "obliterator-cli shred -m strong ~/old-project",
            "obliterator-cli shred --yes --json /srv/exports/2024-*.csv",
        ],
        Run = Run,
    };

    private static int Run(CliContext ctx, ParsedArgs args)
    {
        var s = ctx.Store.Settings;
        var method = Shared.Method(args, s.MethodId);
        var options = new ShredOptions
        {
            Method = method,
            Verify = args.Switch("verify", s.Verify),
            ZeroFinish = args.Switch("zero-finish", s.ZeroFinish),
            RenamePasses = args.Int("rename-passes", 0, 35) ?? Math.Clamp(s.RenamePasses, 0, 35),
        };
        bool quiet = Shared.Quiet(args), json = args.Has("json");

        var paths = PathArgs.ExpandWildcards(args.Positionals, out var unmatched);
        var plan = Operation.Run(ctx, "Measuring", (_, ct) => Task.FromResult(ShredPlan.Build(paths, ct)), new Operation.Options { Quiet = quiet });
        plan.Missing.InsertRange(0, unmatched);

        foreach (var (path, reason) in plan.Refused) ctx.Error($"{Text.Safe(path)}: {Text.Safe(reason)}");
        foreach (var path in plan.Missing)
        {
            if (args.Has("skip-missing")) { if (!quiet) ctx.Warning($"{Text.Safe(path)}: no such file or folder, skipped."); }
            else ctx.Error($"{Text.Safe(path)}: no such file or folder.");
        }
        if (plan.Refused.Count > 0 || (plan.Missing.Count > 0 && !args.Has("skip-missing")))
        {
            ctx.Hint("Nothing was shredded.");
            return ExitCodes.Failed;
        }
        if (plan.Items.Count == 0)
        {
            if (!quiet) ctx.Line("Nothing to shred.");
            return ExitCodes.Ok;
        }

        if (args.Has("dry-run"))
        {
            if (json) Json.Write(ctx.Term.Out, w => plan.WriteJson(w, options));
            else if (!args.Has("quiet"))
            {
                Shared.Print(ctx, plan.Preview(options, s.Benchmark, Shared.Width(ctx), maxItems: int.MaxValue));
                ctx.Line();
                ctx.Line("  Dry run: nothing was changed.");
            }
            return ExitCodes.Ok;
        }

        var preview = quiet || args.Has("yes") ? null : plan.Preview(options, s.Benchmark, ctx.Term.Width);
        if (preview is not null) preview.Add("");
        string question = plan.Items.Count == 1 ? "Shred it permanently? This can't be undone." : "Shred them permanently? This can't be undone.";
        if (!Shared.Confirm(ctx, args, question, preview)) return ExitCodes.NotConfirmed;

        var report = Operation.Run(ctx, "Shredding", (sink, ct) => new Shredder().ShredAsync(plan.Items.Select(i => i.Path), options, sink, ct),
            new Operation.Options { Quiet = quiet });
        Shared.Record(ctx, Source, method, report);

        if (json) Json.Write(ctx.Term.Out, w => Json.Report(w, report, method.Id));
        else
        {
            var outcome = Shared.Outcome(report, Shared.Width(ctx));
            // Quiet still reports failures; they are errors.
            if (!quiet) Shared.Print(ctx, outcome);
            else if (!report.Success) foreach (var line in outcome) ctx.Term.Err.WriteLine(line);
        }
        return Shared.ExitCode(report);
    }
}
