using System.Globalization;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;

namespace Obliterator.Cli.Commands;

/// <summary>Free-space wiping and the drive list.</summary>
internal static class DiskCommands
{
    public const string FreeSpaceSource = "Free space";

    public static CommandSpec WipeFree { get; } = new()
    {
        Name = "wipe-free",
        Summary = "Overwrite a drive's free space",
        Arguments = "[folder]",
        MaxArgs = 1,
        Description = "Fills the free space of the drive that holds <folder> with random data, then deletes the fill. " +
                      "Your files are not touched, but the drive is completely full for a while, so other programs may fail to save meanwhile. " +
                      "The fill files go in <folder>, which must be writable; give a drive root (C:\\ or /) to let Obliterator pick a folder. " +
                      "Without a folder, you can pick a drive from a list.",
        Options = [Opt.Yes, Opt.Quiet, Opt.Json],
        Examples = ["obliterator-cli wipe-free", "obliterator-cli wipe-free D:\\", "obliterator-cli wipe-free /srv --yes"],
        Run = RunWipeFree,
    };

    public static CommandSpec Drives { get; } = new()
    {
        Name = "drives",
        Summary = "List drives with their free space and type",
        Options = [Opt.Json],
        Run = RunDrives,
    };

    private static int RunWipeFree(CliContext ctx, ParsedArgs args)
    {
        bool quiet = Shared.Quiet(args), json = args.Has("json");
        string folder;
        if (args.Positionals.Count == 1) folder = args.Positionals[0];
        else if (ctx.Term.CanPrompt && !json)
        {
            var drive = PickDrive(new Ui(ctx.Term), "Wipe free space on which drive?");
            if (drive is null) return ExitCodes.NotConfirmed;
            folder = drive.Root;
        }
        else throw new UsageException("Name a folder on the drive to clean, such as / or D:\\.", "wipe-free");

        string full;
        try { full = Path.GetFullPath(PathArgs.ExpandHome(folder)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new UsageException($"'{Text.Safe(folder)}' isn't a valid path.", "wipe-free");
        }
        if (!Directory.Exists(full))
        {
            ctx.Error($"{Text.Safe(full)}: no such folder.");
            return ExitCodes.Failed;
        }
        string root = Volumes.RootOf(full) ?? full;
        string work = string.Equals(Path.TrimEndingDirectorySeparator(full), Path.TrimEndingDirectorySeparator(root),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? FreeSpaceWiper.WorkFolderFor(root)
            : full;

        long free;
        try { free = new DriveInfo(OperatingSystem.IsWindows() ? root : full).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ctx.Error($"Can't read the free space of {Text.Safe(root)}: {Text.Safe(ex.Message)}");
            return ExitCodes.Failed;
        }

        var preview = quiet || args.Has("yes") ? null : Preview(root, work, free, ctx.Store.Settings.Benchmark, ctx.Term.Width);
        preview?.Add("");
        if (!Shared.Confirm(ctx, args, "Fill the free space now?", preview)) return ExitCodes.NotConfirmed;

        (long Written, TimeSpan Elapsed, bool Cancelled) result;
        try
        {
            result = Operation.Run(ctx, "Wiping free space on " + Text.Safe(root.TrimEnd('\\')),
                (sink, ct) => FreeSpaceWiper.WipeAsync(work, sink, ct), new Operation.Options { Quiet = quiet });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Error($"Can't write to {Text.Safe(work)}: {Text.Safe(ex.Message)}");
            ctx.Hint("Give a folder you can write to on that drive, such as your home or temp folder.");
            return ExitCodes.Failed;
        }
        try
        {
            ctx.Store.Record(new Core.Settings.ActivityEntry
            {
                WhenUtc = DateTime.UtcNow, Source = FreeSpaceSource, Method = "Random fill", Seconds = result.Elapsed.TotalSeconds,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        if (json)
        {
            Json.Write(ctx.Term.Out, w =>
            {
                w.WriteStartObject();
                w.WriteString("volume", root);
                w.WriteBoolean("cancelled", result.Cancelled);
                w.WriteNumber("bytesWritten", result.Written);
                w.WriteNumber("seconds", Math.Round(result.Elapsed.TotalSeconds, 3));
                w.WriteEndObject();
            });
        }
        else if (!quiet) Shared.Print(ctx, FreeSpaceOutcome(result, Shared.Width(ctx)));
        return result.Cancelled ? ExitCodes.Interrupted : ExitCodes.Ok;
    }

    internal static List<string> FreeSpaceOutcome((long Written, TimeSpan Elapsed, bool Cancelled) result, int width) => result.Cancelled
        ? Ui.Status(Theme.WarnMark, $"Stopped. The fill files were removed; {Format.Bytes(result.Written)} of free space was overwritten.", width)
        : Ui.Status(Theme.CheckMark, $"Overwrote {Format.Bytes(result.Written)} of free space in {Format.Duration(result.Elapsed)}.", width);

    public static List<string> Preview(string root, string work, long free, EngineBenchmark? bench, int width)
    {
        var lines = new List<string>
        {
            "  " + Theme.Title("Wipe free space on " + Text.Safe(root.TrimEnd('\\'))) + Theme.Dim($"  {Format.Bytes(free)} free"),
        };
        foreach (var line in Text.Wrap("Fills the free space with random data, then deletes the fill. Your files are not touched, but the drive will be " +
                                       "completely full for a while: save your work in other programs first.", Math.Max(20, width - 6)))
            lines.Add("    " + line);
        lines.Add("    " + Theme.Dim("Fill files go in " + Text.TruncateMiddle(Text.Safe(SystemInfo.ShortenHome(work)), Math.Max(10, width - 24))));
        if (bench is { DiskWriteBytesPerSecond: > 0 } b)
            lines.Add("  " + Theme.Bold("Time".PadRight(7)) + Levels.About(TimeSpan.FromSeconds(free / b.DiskWriteBytesPerSecond)));
        if (DriveScanner.DetectMedia(root) == StorageMedia.SolidState)
        {
            var wrapped = Text.Wrap("This is an SSD. Its own TRIM already discards deleted blocks, and a fill can't reach its spare area, so this adds wear for little gain.", Math.Max(20, width - 6));
            for (int i = 0; i < wrapped.Count; i++) lines.Add("  " + (i == 0 ? Theme.WarnMark : " ") + " " + Theme.Dim(wrapped[i]));
        }
        return lines;
    }

    /// <summary>A menu of local drives; null if the user backed out or there are none.</summary>
    public static DriveSnapshot? PickDrive(Ui ui, string title)
    {
        var drives = DriveScanner.Scan();
        if (drives.Count == 0)
        {
            ui.Print("  No local drives found.");
            return null;
        }
        var items = drives.Select(d => new MenuItem<DriveSnapshot>(Text.Safe(d.Label), d,
            $"{Format.Bytes(d.Free)} free of {Format.Bytes(d.Total)} {Theme.G.Dot} {MediaName(d)}")).ToList();
        var chosen = new Menu<DriveSnapshot> { Header = ["  " + Theme.Title(title)], Items = items }.Run(ui);
        ui.Clear();
        return chosen?.Value;
    }

    public static string MediaName(DriveSnapshot d) => d.Media switch
    {
        StorageMedia.SolidState => d.Removable ? "flash" : "SSD",
        StorageMedia.Rotational => "HDD",
        _ => d.Removable ? "removable" : "unknown",
    };

    private static int RunDrives(CliContext ctx, ParsedArgs args)
    {
        var drives = DriveScanner.Scan();
        if (args.Has("json"))
        {
            Json.Write(ctx.Term.Out, w =>
            {
                w.WriteStartArray();
                foreach (var d in drives)
                {
                    w.WriteStartObject();
                    w.WriteString("root", d.Root);
                    w.WriteString("label", d.Label);
                    w.WriteString("format", d.Format);
                    w.WriteNumber("free", d.Free);
                    w.WriteNumber("total", d.Total);
                    w.WriteBoolean("removable", d.Removable);
                    w.WriteString("media", d.Media switch { StorageMedia.SolidState => "ssd", StorageMedia.Rotational => "hdd", _ => "unknown" });
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
            return ExitCodes.Ok;
        }
        Shared.Print(ctx, DriveTable(drives, Shared.Width(ctx)));
        return ExitCodes.Ok;
    }

    public static List<string> DriveTable(IReadOnlyList<DriveSnapshot> drives, int width)
    {
        if (drives.Count == 0) return ["  No local drives found."];
        var table = new Table().Add("Drive", flex: true).Add("Format").Add("Free", right: true).Add("Size", right: true).Add("Used", right: true).Add("Type");
        foreach (var d in drives)
        {
            double used = d.Total > 0 ? 1 - (double)d.Free / d.Total : 0;
            table.Row(Text.Safe(d.Label), Text.Safe(d.Format), Format.Bytes(d.Free), Format.Bytes(d.Total),
                (used * 100).ToString("0", CultureInfo.InvariantCulture) + "%", MediaName(d));
        }
        var lines = table.Render(width);
        if (drives.Any(d => d.Media == StorageMedia.SolidState))
            lines.Add("  " + Theme.Dim("On SSDs and flash, overwriting can't reach every internal copy; full-disk encryption is what protects data there."));
        return lines;
    }
}
