using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Core;
using Obliterator.Core.Settings;

namespace Obliterator.Cli.UI;

/// <summary>
/// The start-up banner: the app's logo with a summary of this machine and of Obliterator's state beside it, the
/// way neofetch shows a distribution's logo. It shrinks, then drops the logo, as the window gets smaller.
/// </summary>
internal static class Banner
{
    private const int LargeLogo = 28;   // columns; rows are half that
    private const int SmallLogo = 20;
    private const int InfoMinWidth = 38;
    private static readonly TimeSpan GatherBudget = TimeSpan.FromSeconds(2);

    public sealed record Facts
    {
        public required string System { get; init; }
        public required string Host { get; init; }
        public string? Kernel { get; init; }
        public required string Level { get; init; }
        public string? Trash { get; init; }
        public string? Disk { get; init; }
        public required string Shredded { get; init; }
        public required string Engine { get; init; }
        public bool EngineOk { get; init; } = true;
    }

    /// <summary>
    /// Collects the facts. The bin and the disk are read in parallel under a time limit, so a slow or hung drive
    /// costs at most a moment and its line is simply left out.
    /// </summary>
    public static Facts Gather(CliContext ctx)
    {
        var s = ctx.Store.Settings;
        var log = ctx.Store.Activity;
        var trash = Task.Run(() => TrashLine(ctx, s));
        var disk = Task.Run(DiskLine);
        var system = Task.Run(SystemInfo.OperatingSystemName);
        try { Task.WaitAll([trash, disk, system], GatherBudget); }
        catch (AggregateException) { /* a failed line is left out below */ }

        var method = s.Method;
        string level = $"{method.Level} {Theme.G.Dot} {method.LevelName} ({method.Name})" + (s.Verify ? " + verify" : "");
        string shredded = log.TotalRuns == 0
            ? "nothing yet"
            : $"{Format.Count((int)Math.Min(int.MaxValue, log.TotalFiles), "file")} {Theme.G.Dot} {Format.Bytes(log.TotalBytes)} in {Format.Count(log.TotalRuns, "run")}";
        var test = s.LastSelfTest;
        string engine = test is null ? "self-test not run yet" : (test.Passed ? "self-test passed " : "SELF-TEST FAILED ") + Format.Ago(test.WhenUtc);

        return new Facts
        {
            System = system.IsCompletedSuccessfully ? system.Result : Environment.OSVersion.VersionString,
            Host = SystemInfo.Host,
            Kernel = SystemInfo.Kernel(),
            Level = level,
            Trash = trash.IsCompletedSuccessfully ? trash.Result : null,
            Disk = disk.IsCompletedSuccessfully ? disk.Result : null,
            Shredded = shredded,
            Engine = engine,
            EngineOk = test?.Passed ?? true,
        };
    }

    private static string TrashLine(CliContext ctx, AppSettings s)
    {
        var items = ctx.Bin.GetItems();
        long bytes = items.Sum(i => Math.Max(0, i.Size));
        string content = items.Count == 0 ? "empty" : $"{Format.Count(items.Count, "item")} {Theme.G.Dot} {Format.Bytes(bytes)}";
        return content + $" {Theme.G.Dot} autopilot {Policy.Short(s)}";
    }

    private static string? DiskLine()
    {
        string root = OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\" : "/";
        var drive = new DriveInfo(root);
        if (!drive.IsReady) return null;
        string media = DriveScanner.DetectMedia(root) switch
        {
            StorageMedia.SolidState => $" {Theme.G.Dot} SSD",
            StorageMedia.Rotational => $" {Theme.G.Dot} HDD",
            _ => "",
        };
        return $"{root.TrimEnd('\\')} {Format.Bytes(drive.AvailableFreeSpace)} free of {Format.Bytes(drive.TotalSize)}{media}";
    }

    /// <summary>The banner for a window of the given size.</summary>
    public static List<string> Render(Facts facts, int width, int height, ColorLevel colors, Glyphs glyphs)
    {
        int logoSize = width >= LargeLogo + 3 + InfoMinWidth && height >= 30 ? LargeLogo
            : width >= SmallLogo + 3 + InfoMinWidth && height >= 20 ? SmallLogo
            : 0;
        var info = Info(facts, compact: logoSize < LargeLogo, colors);
        var lines = new List<string> { "" };
        if (logoSize == 0)
        {
            lines.AddRange(info.Take(3).Select(l => "  " + Text.Truncate(l, width - 3)));
            lines.Add("");
            return lines;
        }

        var logo = Logo.Render(logoSize, colors, glyphs);
        int infoWidth = width - 2 - logoSize - 3 - 1;
        int top = Math.Max(0, (logo.Count - info.Count) / 2);
        int rows = Math.Max(logo.Count, info.Count + top);
        string blank = new(' ', logoSize);
        for (int r = 0; r < rows; r++)
        {
            string left = r < logo.Count ? logo[r] : blank;
            int i = r - top;
            string right = i >= 0 && i < info.Count ? Text.Truncate(info[i], infoWidth) : "";
            lines.Add(("  " + left + "   " + right).TrimEnd());
        }
        lines.Add("");
        return lines;
    }

    private static List<string> Info(Facts f, bool compact, ColorLevel colors)
    {
        string title = Theme.Title(Product.Command) + " " + Theme.Dim(Product.Version);
        var lines = new List<string>
        {
            title,
            Theme.Dim(new string(Theme.G.Rule[0], Text.Width(Product.Command + " " + Product.Version))),
            Product.Name + " " + Theme.G.Dot + " " + Product.Tagline,
            "",
        };
        var rows = new List<(string Label, string Value)>
        {
            ("OS", f.System),
            ("Host", f.Host),
        };
        if (f.Kernel is not null && !compact) rows.Add(("Kernel", f.Kernel));
        rows.Add(("Level", f.Level));
        if (f.Trash is not null) rows.Add((Product.BinName == "Trash" ? "Trash" : "Bin", f.Trash));
        if (f.Disk is not null && !compact) rows.Add(("Disk", f.Disk));
        rows.Add(("Shredded", f.Shredded));
        rows.Add(("Engine", f.Engine));
        int labelWidth = rows.Max(r => r.Label.Length) + 2;
        // The values come from the system (os-release, host name, bin metadata): never trusted as terminal input.
        foreach (var (label, value) in rows)
        {
            string shown = Text.Safe(value);
            if (label == "Engine" && !f.EngineOk) shown = Theme.Bad(shown);
            lines.Add(Theme.Bold(Theme.Accented(label.PadRight(labelWidth))) + shown);
        }

        if (!compact && colors is ColorLevel.TrueColor or ColorLevel.Ansi256)
        {
            lines.Add("");
            lines.Add(Swatches(colors));
        }
        return lines;
    }

    /// <summary>The palette as a row of blocks, as neofetch ends its summary.</summary>
    private static string Swatches(ColorLevel colors)
    {
        var palette = new[]
        {
            Rgb.Parse("#07110E"), Rgb.Parse("#12221E"), Rgb.Parse("#0E9C7C"), Theme.Ink, Theme.Accent,
            Rgb.Parse("#34E8BE"), Rgb.Parse("#C6FFE9"), Theme.Warning, Theme.Danger,
        };
        return string.Concat(palette.Select(c => Ansi.Bg(c, colors) + "   ")) + Ansi.Reset;
    }

    /// <summary>One line for narrow windows and the help screen's header.</summary>
    public static string TitleLine() =>
        Theme.Title(Product.Command) + " " + Theme.Dim(Product.Version + " " + Theme.G.Dot + " " + Product.Tagline);
}
