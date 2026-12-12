using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;

namespace Obliterator.Cli.Commands;

/// <summary>Health checks: the same start-up checks the desktop app runs, reported one by one.</summary>
internal static class DoctorCommand
{
    private static readonly TimeSpan LeftoverAge = TimeSpan.FromMinutes(15);

    internal enum Status { Ok, Info, Warn, Fail }

    internal sealed record Check(string Name, Status Status, string Detail);

    public static CommandSpec Spec { get; } = new()
    {
        Name = "doctor",
        Summary = "Check the engine, random generator and drives",
        Description = "Runs the engine self-test (writes a marker, shreds it and checks no trace is left), tests the random " +
                      "generator, measures throughput for time estimates, looks for SSDs and cloud-synced folders, and removes " +
                      "files an interrupted free-space wipe may have left behind. Exits with 1 if a check fails.",
        Options = [Opt.Json],
        Run = Run,
    };

    private static int Run(CliContext ctx, ParsedArgs args)
    {
        bool json = args.Has("json");
        var checks = RunChecks(ctx, quiet: json, print: json ? null : line => { ctx.Term.Out.WriteLine(line); ctx.Term.Out.Flush(); });
        if (json)
        {
            Json.Write(ctx.Term.Out, w =>
            {
                w.WriteStartObject();
                w.WriteBoolean("passed", checks.All(c => c.Status != Status.Fail));
                w.WriteStartArray("checks");
                foreach (var c in checks)
                {
                    w.WriteStartObject();
                    w.WriteString("name", c.Name);
                    w.WriteString("status", c.Status.ToString().ToLowerInvariant());
                    w.WriteString("detail", Text.Strip(c.Detail));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }
        return checks.Any(c => c.Status == Status.Fail) ? ExitCodes.Failed : ExitCodes.Ok;
    }

    /// <summary>Runs every check, showing a spinner for each and handing each result line to <paramref name="print"/>.</summary>
    public static List<Check> RunChecks(CliContext ctx, bool quiet, Action<string>? print, bool keysCancel = false)
    {
        var results = new List<Check>();
        var options = new Operation.Options { Quiet = quiet, KeysCancel = keysCancel };
        void Add(string title, Func<CancellationToken, Task<Check>> work)
        {
            var check = Operation.Run(ctx, title, (_, ct) => work(ct), options);
            results.Add(check);
            print?.Invoke(Line(check));
        }

        Add("Fingerprinting the executable", async ct =>
        {
            string? exe = Environment.ProcessPath;
            if (exe is null || !File.Exists(exe)) return new Check("Executable", Status.Info, "path unknown");
            string hash = await Maintenance.Sha256Async(exe, ct).ConfigureAwait(false);
            return new Check("Executable", Status.Info, $"sha256 {hash}");
        });

        Add("Testing the shred engine", async ct =>
        {
            var result = await EngineDiagnostics.RunSelfTestAsync(ct).ConfigureAwait(false);
            ctx.UpdateSettings(s => s.LastSelfTest = result);
            return new Check("Shred engine", result.Passed ? Status.Ok : Status.Fail, Theme.Fold(result.Summary));
        });

        Add("Testing the random generator", ct => Task.Run(() =>
        {
            var r = RandomHealth.Run();
            return new Check("Random generator", r.Passed ? Status.Ok : Status.Fail,
                r.Passed ? $"{r.Samples} samples passed the FIPS 140-2 tests" : $"{r.FailedSamples} of {r.Samples} samples failed the FIPS 140-2 tests");
        }, ct));

        Add("Measuring speed", async ct =>
        {
            var bench = await EngineDiagnostics.MeasureThroughputAsync(ct).ConfigureAwait(false);
            ctx.UpdateSettings(s => s.Benchmark = bench);
            return new Check("Speed", Status.Info, $"disk {Format.Rate(bench.DiskWriteBytesPerSecond)}, random data {Format.Rate(bench.RandomBytesPerSecond)}");
        });

        Add("Looking at drives", ct => Task.Run(() =>
        {
            var drives = DriveScanner.Scan();
            var flash = drives.Where(d => d.Media == StorageMedia.SolidState).Select(d => Text.Safe(d.Root.TrimEnd('\\'))).ToList();
            if (drives.Count == 0) return new Check("Drives", Status.Warn, "no local drives found");
            return flash.Count == 0
                ? new Check("Drives", Status.Ok, Format.Count(drives.Count, "drive") + ", no SSDs")
                : new Check("Drives", Status.Warn, $"{string.Join(", ", flash)} {(flash.Count == 1 ? "is an SSD" : "are SSDs")}: overwriting can't reach every internal copy; use full-disk encryption");
        }, ct));

        Add("Looking for cloud folders", ct => Task.Run(() =>
        {
            var synced = SyncFolders.Detect();
            return synced.Count == 0
                ? new Check("Cloud folders", Status.Ok, "none found")
                : new Check("Cloud folders", Status.Warn, string.Join(", ", synced.Select(f => $"{Text.Safe(f.Provider)} ({Text.Safe(SystemInfo.ShortenHome(f.Path))})")) +
                                                          ": shredding there doesn't reach the online copy or its version history");
        }, ct));

        Add("Cleaning up leftovers", ct => Task.Run(() =>
        {
            var dirs = new List<string> { Path.GetTempPath() };
            dirs.AddRange(DriveScanner.Scan().Select(d => d.Root));
            if (!OperatingSystem.IsWindows())
                dirs.AddRange([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "/var/tmp", "/tmp"]);
            var result = Maintenance.CleanLeftovers(dirs, [], LeftoverAge);
            return new Check("Leftovers", Status.Ok, result.Items == 0 ? "none" : $"removed {Format.Count(result.Items, "item")} ({Format.Bytes(result.Bytes)}) left by interrupted runs");
        }, ct));

        Add("Checking preferences", ct => Task.Run(() =>
        {
            ctx.Store.ReloadSettings();
            bool saved = ctx.Store.Save();
            return new Check("Preferences", saved ? Status.Ok : Status.Fail,
                (saved ? "" : "can't be saved: ") + Text.Safe(ctx.Store.SettingsPath));
        }, ct));

        return results;
    }

    public static string Line(Check c)
    {
        string mark = c.Status switch
        {
            Status.Ok => Theme.CheckMark,
            Status.Fail => Theme.CrossMark,
            Status.Warn => Theme.WarnMark,
            _ => Theme.Dim(Theme.G.Bullet),
        };
        string detail = c.Status == Status.Fail ? Theme.Bad(c.Detail) : c.Status == Status.Info ? Theme.Dim(c.Detail) : c.Detail;
        return $"  {mark} {Theme.Bold(c.Name.PadRight(17))}{detail}";
    }
}
