using Obliterator.Core;
using Obliterator.Core.Settings;
using Obliterator.Core.Trash;

namespace Obliterator.App.Services;

/// <summary>Headless command line: obliterator cli shred|empty-trash|wipe-free|methods.</summary>
internal static class Cli
{
    public static int Run(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            // WinExe has no console of its own; borrow the parent terminal's.
            try { Core.Native.WinNative.AttachConsole(-1); } catch { }
            try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
            Console.WriteLine();
        }

        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h" or "/?") { PrintHelp(); return 0; }
            if (args[0] == "--version") { Console.WriteLine($"{Brand.Name} {Brand.Version}"); return 0; }

            var store = new SettingsStore();
            string cmd = args[0];
            var rest = args[1..].ToList();
            bool yes = rest.Remove("--yes") | rest.Remove("-y");
            bool quiet = rest.Remove("--quiet") | rest.Remove("-q");
            var options = store.Settings.ToShredOptions();
            int mi = rest.IndexOf("--method");
            if (mi >= 0)
            {
                // FromId falls back to the default method; a typo must not silently pick a weaker one.
                string? id = mi + 1 < rest.Count ? rest[mi + 1] : null;
                var method = WipeMethods.All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
                if (method is null) { Console.Error.WriteLine($"Unknown method '{id}'. Run 'cli methods' for the list."); return 2; }
                options = options with { Method = method };
                rest.RemoveRange(mi, 2);
            }
            if (rest.Remove("--no-verify")) options = options with { Verify = false };
            // Anything else starting with "--" is a mistyped option, not a path to shred.
            if (rest.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal)) is { } unknown)
            {
                Console.Error.WriteLine($"Unknown option '{unknown}'.");
                return 2;
            }

            switch (cmd)
            {
                case "methods":
                    foreach (var m in WipeMethods.All) Console.WriteLine($"  {m.Id,-10} {m.Name} ({m.ShortName}) — {m.Description}");
                    return 0;

                case "shred":
                    if (rest.Count == 0) { Console.Error.WriteLine("No paths given."); return 2; }
                    if (!yes && !Confirm($"Permanently shred {rest.Count} item(s) with {options.Method.Name}? This cannot be undone.")) return 1;
                    return Report(RunWithProgress((p, ct) => new Shredder().ShredAsync(rest, options, p, ct), quiet), store, "Command line", options.Method, quiet);

                case "empty-trash":
                {
                    var bin = TrashBin.ForCurrentPlatform();
                    var items = bin.GetItems();
                    if (items.Count == 0) { if (!quiet) Console.WriteLine("Trash is already empty."); return 0; }
                    if (!yes && !Confirm($"Shred {items.Count} item(s) in the trash? This cannot be undone.")) return 1;
                    var trashOptions = store.Settings.ToTrashOptions();
                    return Report(RunWithProgress((p, ct) => bin.ShredAsync(items, trashOptions, p, ct), quiet), store, "Trash (command line)", trashOptions.Method, quiet);
                }

                case "wipe-free":
                {
                    if (rest.Count == 0) { Console.Error.WriteLine("Give a folder on the volume to clean, e.g. C:\\ or /home."); return 2; }
                    if (!yes && !Confirm($"Fill all free space on the volume of {rest[0]} with random data, then release it?")) return 1;
                    using var cts = new CancellationTokenSource();
                    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
                    var progress = new ConsoleProgress<FreeSpaceProgress>(p =>
                    { if (!quiet) Console.Write($"\r  {p.Phase}: {p.Fraction:P0}  {Format.Bytes(p.BytesDone)}  {Format.Rate(p.BytesPerSecond)}      "); });
                    var r = FreeSpaceWiper.WipeAsync(rest[0], progress, cts.Token).GetAwaiter().GetResult();
                    Console.WriteLine();
                    Console.WriteLine(r.Cancelled ? "Cancelled." : $"Done: overwrote {Format.Bytes(r.BytesWritten)} of free space in {Format.Duration(r.Elapsed)}.");
                    return r.Cancelled ? 1 : 0;
                }

                default:
                    Console.Error.WriteLine($"Unknown command '{cmd}'.");
                    PrintHelp();
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Error: " + ex.Message);
            return 3;
        }
    }

    private static ShredReport RunWithProgress(Func<IProgress<ShredProgress>, CancellationToken, Task<ShredReport>> run, bool quiet)
    {
        using var cts = new CancellationTokenSource();
        // Ctrl+C stops cleanly between writes instead of killing the process mid-file.
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        bool shown = false;
        var progress = new ConsoleProgress<ShredProgress>(p =>
        {
            if (quiet || p.ItemsTotal == 0) return;
            shown = true;
            Console.Write($"\r  {p.Fraction:P0}  {p.ItemsDone}/{p.ItemsTotal} items  {Format.Rate(p.BytesPerSecond)}        ");
        });
        var report = run(progress, cts.Token).GetAwaiter().GetResult();
        if (shown) Console.WriteLine();
        return report;
    }

    private static int Report(ShredReport r, SettingsStore store, string source, WipeMethod method, bool quiet)
    {
        store.Record(new ActivityEntry
        {
            WhenUtc = DateTime.UtcNow, Source = source, Method = method.Name,
            Files = r.FilesShredded + r.FilesDeletedOnly, Bytes = r.BytesShredded, Errors = r.ErrorCount, Seconds = r.Elapsed.TotalSeconds,
        });
        if (!quiet || r.ErrorCount > 0)
        {
            Console.WriteLine($"Shredded {r.FilesShredded} file(s), {Format.Bytes(r.BytesShredded)}, removed {r.DirectoriesRemoved} folder(s) in {Format.Duration(r.Elapsed)}.");
            foreach (var i in r.Issues) Console.WriteLine($"  {(i.Kind == IssueKind.Error ? "ERROR" : "note ")}  {i.Path}: {i.Message}");
        }
        return r.Success ? 0 : 1;
    }

    /// <summary>
    /// Writes progress on the reporting thread. <see cref="Progress{T}"/> would post it to the thread pool
    /// here (there is no UI thread), so the last update could land after the summary line.
    /// </summary>
    private sealed class ConsoleProgress<T>(Action<T> write) : IProgress<T>
    {
        private readonly Lock _lock = new();
        public void Report(T value) { lock (_lock) write(value); }
    }

    private static bool Confirm(string question)
    {
        if (OperatingSystem.IsWindows() && !Console.IsInputRedirected)
        {
            // The Windows build is a windowed program that borrows the shell's console. The shell
            // doesn't wait for it and keeps reading the keyboard, so it would get the answer instead.
            Console.Error.WriteLine(question);
            Console.Error.WriteLine("Run the command again with --yes to confirm.");
            return false;
        }
        Console.Write(question + " [y/N] ");
        var answer = Console.ReadLine();
        return answer is not null && answer.Trim().Equals("y", StringComparison.OrdinalIgnoreCase);
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Obliterator — secure file shredder

            Usage:
              Obliterator                         open the app
              Obliterator --shred <paths...>      confirm-and-shred window (used by the context menu)
              Obliterator --background            run the trash autopilot in the tray
              Obliterator cli shred <paths...>    shred files/folders   [--method id] [--no-verify] [--yes]
              Obliterator cli empty-trash         shred everything in the trash / recycle bin  [--yes]
              Obliterator cli wipe-free <dir>     overwrite free space on that volume  [--yes]
              Obliterator cli methods             list erasure methods

            For servers and terminals, obliterator-cli is a full command-line version
            with an interactive menu. It is published next to this app's releases.
            """);
    }
}
