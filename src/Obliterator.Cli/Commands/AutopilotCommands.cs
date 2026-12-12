using System.Globalization;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;
using Obliterator.Core.Settings;
using Obliterator.Core.Trash;

namespace Obliterator.Cli.Commands;

/// <summary>The trash autopilot: its setting, and a foreground runner for servers (systemd, Task Scheduler, cron).</summary>
internal static class AutopilotCommands
{
    private static readonly TimeSpan SettingsPoll = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(10);

    public static CommandSpec Status { get; } = new()
    {
        Name = "autopilot status",
        Aliases = ["autopilot"],
        Summary = $"Show what the {Product.BinName} autopilot does",
        Options = [Opt.Json],
        Run = RunStatus,
    };

    public static CommandSpec Set { get; } = new()
    {
        Name = "autopilot set",
        Summary = "Change what the autopilot does",
        Arguments = "<mode> [age]",
        MinArgs = 1,
        MaxArgs = 2,
        Description = $"off: leave the {Product.BinName} alone. instant: shred everything as soon as it lands in the bin. " +
                      "older-than <age>: shred items once they have been in the bin that long. every <interval>: empty the whole bin on a schedule. " +
                      "Ages are written 30m, 12h, 7d or 2w. The desktop app applies the setting while it runs; on a server, run 'autopilot run'.",
        Options = [Opt.Method],
        Examples = ["obliterator-cli autopilot set older-than 7d", "obliterator-cli autopilot set every 12h -m strong", "obliterator-cli autopilot set off"],
        Run = RunSet,
    };

    public static CommandSpec RunCommand { get; } = new()
    {
        Name = "autopilot run",
        Summary = "Run the autopilot (for services and cron)",
        Description = "Watches the bin and applies the autopilot setting until stopped with Ctrl+C or a termination signal, logging " +
                      "each run. Setting changes are picked up without a restart. With --once it applies the setting a single time " +
                      "and exits, for cron or a scheduled task. Refuses to start while the desktop app runs (it already does this) unless --force.",
        Options =
        [
            new("once", null, "Apply the setting once, then exit"),
            new("force", null, "Run even if the desktop app is running"),
        ],
        Examples = ["obliterator-cli autopilot run", "obliterator-cli autopilot run --once"],
        Run = RunRun,
    };

    // ---- status --------------------------------------------------------------------------------------------

    private static int RunStatus(CliContext ctx, ParsedArgs args)
    {
        var s = ctx.Store.Settings;
        bool desktop = UserScope.IsDesktopAppRunning();
        var due = Due(ctx.Bin.GetItems(), s, DateTime.UtcNow);
        DateTime? next = s.TrashMode == TrashMode.Interval ? (s.LastIntervalRunUtc ?? DateTime.UtcNow) + s.TrashSpan() : null;

        if (args.Has("json"))
        {
            Json.Write(ctx.Term.Out, w =>
            {
                w.WriteStartObject();
                w.WriteString("mode", s.TrashMode switch { TrashMode.Instant => "instant", TrashMode.OlderThan => "older-than", TrashMode.Interval => "every", _ => "off" });
                if (s.TrashMode is TrashMode.OlderThan or TrashMode.Interval) w.WriteString("age", Ages.Compact(s.TrashAmount, s.TrashUnit));
                w.WriteString("method", s.TrashMethod.Id);
                w.WriteBoolean("desktopAppRunning", desktop);
                w.WriteNumber("dueItems", due.Count);
                w.WriteNumber("dueBytes", due.Sum(i => Math.Max(0, i.Size)));
                w.Date("nextRun", next);
                w.WriteEndObject();
            });
            return ExitCodes.Ok;
        }
        Shared.Print(ctx, StatusLines(s, desktop, due, next));
        return ExitCodes.Ok;
    }

    /// <summary>The items the current setting would shred now.</summary>
    public static List<TrashItem> Due(IReadOnlyList<TrashItem> items, AppSettings s, DateTime nowUtc) => s.TrashMode switch
    {
        TrashMode.OlderThan => TrashAutopilot.OlderThan(items, s.TrashSpan(), nowUtc).ToList(),
        TrashMode.Interval => items.ToList(),
        TrashMode.Instant => items.Where(i => i.DeletedAtUtc is { } d && d >= (s.InstantModeSinceUtc ?? nowUtc).AddSeconds(-5)).ToList(),
        _ => [],
    };

    public static List<string> StatusLines(AppSettings s, bool desktopRunning, IReadOnlyList<TrashItem> due, DateTime? next)
    {
        var g = Theme.G;
        string Label(string text) => "  " + Theme.Bold(text.PadRight(11));
        var lines = new List<string>
        {
            Label("Autopilot") + (s.TrashMode == TrashMode.Off ? Theme.Dim("off") : Theme.Accented(Policy.Describe(s))),
            Label("Level") + $"{s.TrashMethod.Level} {g.Dot} {s.TrashMethod.LevelName} " + Theme.Dim($"({Theme.Fold(s.TrashMethod.Name)})"),
        };
        if (s.TrashMode != TrashMode.Off)
        {
            string dueText = due.Count == 0 ? "nothing" : $"{Format.Count(due.Count, "item")} {g.Dot} {Format.Bytes(due.Sum(i => Math.Max(0, i.Size)))}";
            if (s.TrashMode == TrashMode.Interval && next is { } n)
                dueText += Theme.Dim(n <= DateTime.UtcNow ? "  next run: as soon as it runs" : "  next run: " + n.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            lines.Add(Label(s.TrashMode == TrashMode.Interval ? "In the bin" : "Due now") + dueText);
            lines.Add(Label("Applied by") + (desktopRunning
                ? "the desktop app (running)"
                : Theme.Caution("nothing right now") + Theme.Dim($": start the desktop app or '{Product.Command} autopilot run'")));
        }
        return lines;
    }

    // ---- set -----------------------------------------------------------------------------------------------

    private static int RunSet(CliContext ctx, ParsedArgs args)
    {
        string mode = args.Positionals[0].ToLowerInvariant();
        string? ageText = args.Positionals.Count > 1 ? args.Positionals[1] : null;
        var method = args.Value("method") is { } m ? Levels.Resolve(m) ?? throw new UsageException($"Unknown security level '{Text.Safe(m)}'. Use {Levels.Accepted}.", "autopilot set") : null;

        TrashMode target;
        int amount = 0;
        TimeUnitKind unit = TimeUnitKind.Days;
        switch (mode)
        {
            case "off": target = TrashMode.Off; break;
            case "instant" or "instantly": target = TrashMode.Instant; break;
            case "older-than" or "olderthan" or "after": target = TrashMode.OlderThan; break;
            case "every" or "interval" or "schedule": target = TrashMode.Interval; break;
            default:
                string hint = CommandLine.Suggest(mode, ["off", "instant", "older-than", "every"]) is { } sug ? $" Did you mean '{sug}'?" : "";
                throw new UsageException($"Unknown mode '{Text.Safe(mode)}'. Use off, instant, older-than <age> or every <interval>.{hint}", "autopilot set");
        }
        bool needsAge = target is TrashMode.OlderThan or TrashMode.Interval;
        if (needsAge)
        {
            if (ageText is null) throw new UsageException($"'{mode}' needs an age, such as 7d or 12h.", "autopilot set");
            if (!Ages.TryParse(ageText, out amount, out unit, out string error)) throw new UsageException(error, "autopilot set");
        }
        else if (ageText is not null) throw new UsageException($"'{mode}' doesn't take an age.", "autopilot set");

        bool saved = ctx.UpdateSettings(s =>
        {
            if (needsAge) { s.TrashAmount = amount; s.TrashUnit = unit; }
            if (method is not null) s.TrashMethodId = method.Id;
            s.SetTrashMode(target, DateTime.UtcNow);
        });
        if (!saved)
        {
            ctx.Error($"Couldn't save {Text.Safe(ctx.Store.SettingsPath)}.");
            return ExitCodes.Failed;
        }

        var settings = ctx.Store.Settings;
        ctx.Line($"  {Theme.CheckMark} Autopilot: {Policy.Describe(settings)}" + (target == TrashMode.Off ? "" : Theme.Dim($" (level {settings.TrashMethod.Level}, {settings.TrashMethod.LevelName})")));
        if (target == TrashMode.Instant)
            ctx.Line("    " + Theme.Caution($"Anything deleted to the {Product.BinName} from now on is shredded within seconds, with no way to restore it."));
        if (target != TrashMode.Off && !UserScope.IsDesktopAppRunning())
            ctx.Line("    " + Theme.Dim($"It applies while the desktop app or '{Product.Command} autopilot run' is running."));
        return ExitCodes.Ok;
    }

    // ---- run -----------------------------------------------------------------------------------------------

    private static int RunRun(CliContext ctx, ParsedArgs args)
    {
        if (!args.Has("force") && UserScope.IsDesktopAppRunning())
        {
            ctx.Error("The desktop app is running and already applies the autopilot. Add --force to run anyway.");
            return ExitCodes.Failed;
        }
        var store = ctx.Store;
        var log = new Log(ctx.Term.Out);
        bool once = args.Has("once");
        var token = ctx.Signals.BeginOperation();
        var autopilot = new TrashAutopilot(ctx.Bin, store);
        int runs = 0, failures = 0;
        using var idle = new ManualResetEventSlim(true);
        autopilot.BusyChanged += b => { if (b) idle.Reset(); else idle.Set(); };
        autopilot.Completed += (report, items, bytes) =>
        {
            Interlocked.Increment(ref runs);
            if (!report.Success) Interlocked.Increment(ref failures);
            string what = $"{Format.Count(items, "item")} ({Format.Bytes(bytes)})";
            if (report.Cancelled) log.Write($"Stopped while shredding {what}.");
            else if (report.ErrorCount == 0) log.Write($"Shredded {what} in {Format.Duration(report.Elapsed)}.");
            else
            {
                log.Write($"Shredded {what} with {Format.Count(report.ErrorCount, "error")}:");
                foreach (var issue in report.Issues.Where(i => i.Kind == IssueKind.Error).Take(20))
                    log.Write($"  {Text.Safe(issue.Path)}: {Text.Safe(issue.Message)}");
            }
        };

        try
        {
            var settings = store.Settings;
            if (once)
            {
                if (settings.TrashMode == TrashMode.Off)
                {
                    log.Write("The autopilot is off; nothing to do. Turn it on with 'autopilot set'.");
                    return ExitCodes.Ok;
                }
                log.Write($"Applying: {Policy.Describe(settings)}.");
                var sweep = autopilot.SweepAsync();
                while (!sweep.IsCompleted && !token.IsCancellationRequested) ((IAsyncResult)sweep).AsyncWaitHandle.WaitOne(Ui.Tick);
                if (token.IsCancellationRequested) return Stop(autopilot, idle, log, interrupted: true);
                sweep.GetAwaiter().GetResult();
                if (runs == 0) log.Write("Nothing is due.");
                return failures > 0 ? ExitCodes.Failed : ExitCodes.Ok;
            }

            log.Write($"{Product.Command} {Product.Version}: autopilot running (pid {Environment.ProcessId}).");
            log.Write(settings.TrashMode == TrashMode.Off
                ? "The autopilot is off; waiting for it to be turned on ('autopilot set')."
                : $"Policy: {Policy.Describe(settings)}, level {settings.TrashMethod.Level} ({settings.TrashMethod.LevelName}).");
            foreach (var dir in ctx.Bin.GetDataDirectories()) log.Write("Watching " + Text.Safe(dir));
            autopilot.Start();

            var lastWrite = SettingsTime(store);
            string lastPolicy = PolicyKey(settings);
            while (!token.WaitHandle.WaitOne(SettingsPoll))
            {
                var write = SettingsTime(store);
                if (write == lastWrite) continue;
                lastWrite = write;
                store.ReloadSettings();
                string policy = PolicyKey(store.Settings);
                if (policy == lastPolicy) continue; // e.g. the autopilot recording its own last run
                lastPolicy = policy;
                log.Write(store.Settings.TrashMode == TrashMode.Off
                    ? "Settings changed: the autopilot is now off."
                    : $"Settings changed: {Policy.Describe(store.Settings)}, level {store.Settings.TrashMethod.Level} ({store.Settings.TrashMethod.LevelName}).");
                autopilot.Reconfigure();
            }
            return Stop(autopilot, idle, log, interrupted: !ctx.Signals.Terminating);
        }
        finally
        {
            autopilot.Dispose();
            ctx.Signals.EndOperation();
        }
    }

    /// <summary>Cancels a run in progress and gives it a moment to finish the file it is on.</summary>
    private static int Stop(TrashAutopilot autopilot, ManualResetEventSlim idle, Log log, bool interrupted)
    {
        log.Write("Stopping" + (idle.IsSet ? "." : $"; finishing the current write {Theme.G.Ellipsis}"));
        autopilot.Dispose();
        if (!idle.Wait(StopGrace)) log.Write("A run was still busy when the grace period ended.");
        log.Write("Stopped.");
        // A service manager's stop is a normal end; Ctrl+C is reported as an interruption.
        return interrupted ? ExitCodes.Interrupted : ExitCodes.Ok;
    }

    private static DateTime SettingsTime(SettingsStore store)
    {
        try { return File.GetLastWriteTimeUtc(store.SettingsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    private static string PolicyKey(AppSettings s) => $"{s.TrashMode}|{s.TrashAmount}|{s.TrashUnit}|{s.TrashMethodId}|{s.Verify}|{s.ZeroFinish}|{s.RenamePasses}";

    /// <summary>Timestamped lines, flushed at once so a service log shows them as they happen.</summary>
    private sealed class Log(TextWriter output)
    {
        private readonly Lock _gate = new();

        public void Write(string message)
        {
            lock (_gate)
            {
                output.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message);
                output.Flush();
            }
        }
    }
}
