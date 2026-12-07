using Avalonia;
using Obliterator.App.Services;
using Obliterator.Core.Integration;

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

        using var instance = SingleInstance.Acquire();
        if (!instance.IsPrimary)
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
}

internal sealed class LaunchArgs
{
    public bool Background { get; private init; }
    public bool Uninstall { get; private init; }
    public bool Cli { get; private init; }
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

        var result = new LaunchArgs
        {
            Background = args.Contains("--background"),
            Uninstall = args.Contains("--uninstall"),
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
