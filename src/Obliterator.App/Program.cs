using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Obliterator.App.Services;
using Obliterator.Core.Integration;
using Obliterator.Core.Settings;

namespace Obliterator.App;

internal static class Program
{
    /// <summary>Parsed command line for this launch.</summary>
    public static LaunchArgs Launch { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        // Developer tool: regenerate the icon files from the same renderer the app uses.
        if (args.Length == 2 && args[0] == "--export-icons")
        {
            Views.LogoRenderer.ExportIcons(args[1]);
            return 0;
        }

        Launch = LaunchArgs.Parse(args);

        if (Launch.Cli)
            return Cli.Run(Launch.CliArgs);

        if (Launch.Uninstall)
        {
            SingleInstance.TrySend(["QUIT"]);
            Thread.Sleep(500);
            SystemIntegration.ForCurrentPlatform().Uninstall();
            return 0;
        }

        // Started by another copy that is handing over to us (usually right after installing): let it exit
        // first, or we'd find it still running and pass our window straight back to it.
        if (Launch.HandoverFrom is int previous) WaitForExit(previous, TimeSpan.FromSeconds(15));

        using var instance = Launch.HandoverFrom is null ? SingleInstance.Acquire() : AcquireAfterHandover();
        if (!instance.IsPrimary && !OffersUpdate())
        {
            // Another Obliterator is running (the background agent, or the first window of a
            // multi-selection): hand our request over and exit.
            var lines = Launch.ShredPaths.Count > 0
                ? Launch.ShredPaths.Select(p => SingleInstance.PathMessage(Path.GetFullPath(p), Launch.QuickShred)).ToList()
                : Launch.Background ? new List<string>() : ["SHOW"];
            if (lines.Count == 0 || SingleInstance.TrySend(lines)) return 0;
            // The other instance didn't respond: carry on as a separate instance.
        }

        instance.StartServer(); // listen immediately so a multi-selection's other launches connect fast
        App.Instance = instance;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new X11PlatformOptions { WmClass = "Obliterator" })
            .LogToTrace();

    /// <summary>
    /// A newer download started while an older copy runs (usually the installed one, in the tray). Handing the
    /// window over would show the old version and the update would never be offered, so this copy runs alongside
    /// it instead; the old one is asked to quit only if the user accepts the update.
    /// </summary>
    private static bool OffersUpdate()
    {
        if (Launch.Background || Launch.ShredPaths.Count > 0) return false;
        try
        {
            var offer = AppServices.DecideInstallOffer(SystemIntegration.ForCurrentPlatform(), new SettingsStore().Settings);
            return offer.Kind == InstallOfferKind.Update;
        }
        catch { return false; }
    }

    /// <summary>
    /// The copy that handed over has exited, but when it was an update the old version it asked to quit may take a
    /// moment longer to let go of the single instance. Keep trying briefly rather than handing our window back to it.
    /// </summary>
    private static SingleInstance AcquireAfterHandover()
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var instance = SingleInstance.Acquire();
            if (instance.IsPrimary || DateTime.UtcNow >= deadline) return instance;
            instance.Dispose();
            Thread.Sleep(200);
        }
    }

    private static void WaitForExit(int pid, TimeSpan timeout)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.WaitForExit(timeout);
        }
        catch (ArgumentException) { }          // already gone
        catch (InvalidOperationException) { }
    }

    /// <summary>
    /// Starts <paramref name="exe"/> to take over from this process, which must exit right after. The new
    /// process skips the splash and waits for this one to be gone before it claims the single instance.
    /// </summary>
    public static void StartHandover(string exe)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
        };
        start.ArgumentList.Add(LaunchArgs.HandoverFlag);
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"Couldn't start {Path.GetFileName(exe)}.");
    }
}

internal sealed class LaunchArgs
{
    public const string HandoverFlag = "--handover";

    public bool Background { get; private init; }
    public bool Uninstall { get; private init; }
    public bool Cli { get; private init; }
    /// <summary>Process id of the copy that started this one to take over from it (see <see cref="Program.StartHandover"/>).</summary>
    public int? HandoverFrom { get; private init; }
    /// <summary>Launched from a context menu with --shred: show the compact confirm window.</summary>
    public bool QuickShred { get; private set; }
    public string[] CliArgs { get; private init; } = [];
    public List<string> ShredPaths { get; } = new();

    public static LaunchArgs Parse(string[] args)
    {
        if (args.Length > 0 && args[0] is "cli" or "--cli")
            return new LaunchArgs { Cli = true, CliArgs = args[1..] };
        if (args.Length > 0 && args[0] is "--help" or "-h" or "/?" or "--version")
            return new LaunchArgs { Cli = true, CliArgs = args };

        int h = Array.IndexOf(args, HandoverFlag);
        int? handover = h >= 0 && h + 1 < args.Length &&
                        int.TryParse(args[h + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) ? pid : null;
        // The pid is a value, not a file to open; drop it so it can't be mistaken for a dropped path.
        if (handover is not null) args = [.. args[..(h + 1)], .. args[(h + 2)..]];

        var result = new LaunchArgs
        {
            Background = args.Contains("--background"),
            Uninstall = args.Contains("--uninstall"),
            HandoverFrom = handover,
        };
        int i = Array.IndexOf(args, "--shred");
        if (i >= 0)
        {
            result.QuickShred = true;
            foreach (var a in args.Skip(i + 1))
            {
                if (a.StartsWith("--", StringComparison.Ordinal)) break;
                if (!string.IsNullOrWhiteSpace(a)) result.ShredPaths.Add(a);
            }
        }
        else
        {
            // Files dropped on the executable / passed by a launcher open the main window pre-filled.
            foreach (var a in args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)))
                if (File.Exists(a) || Directory.Exists(a)) result.ShredPaths.Add(a);
        }
        return result;
    }
}
