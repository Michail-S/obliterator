using System.Globalization;
using Obliterator.Cli.Terminal;
using Obliterator.Core;

namespace Obliterator.Cli.Services;

/// <summary>Naming and parsing of security levels (erasure methods) on the command line.</summary>
internal static class Levels
{
    public const string Accepted = "zero, nist, randzero, dod3, dod7, schneier, gutmann, a level 1-6, or a level name (quick, standard, discreet, strong, paranoid, maximum)";

    /// <summary>
    /// A method by id ("dod3"), level number ("4") or level name ("strong"). Level 5 has two methods; the number and
    /// name pick the first (DoD ECE). Returns null for anything else: a typo must never silently pick a weaker level.
    /// </summary>
    public static WipeMethod? Resolve(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        var byId = WipeMethods.All.FirstOrDefault(m => string.Equals(m.Id, text, StringComparison.OrdinalIgnoreCase));
        if (byId is not null) return byId;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int level))
            return WipeMethods.All.FirstOrDefault(m => m.Level == level);
        return WipeMethods.All.FirstOrDefault(m => string.Equals(m.LevelName, text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"Standard (NIST 800-88 Clear, 1 pass)"</summary>
    public static string Short(WipeMethod m) => $"{m.LevelName} ({m.Name}, {m.ShortName})";

    /// <summary>Six squares, as many filled as the level.</summary>
    public static string Bar(int level)
    {
        var g = Theme.G;
        string on = string.Concat(Enumerable.Repeat(g.LevelOn, Math.Clamp(level, 0, 6)));
        string off = string.Concat(Enumerable.Repeat(g.LevelOff, 6 - Math.Clamp(level, 0, 6)));
        return Theme.Accented(on) + Theme.Dim(off);
    }

    /// <summary>Expected time for <paramref name="bytes"/> from the last speed measurement ("about 4 min 2 s"), or null before there is one.</summary>
    public static string? Estimate(long bytes, WipeMethod method, bool zeroFinish, bool verify, EngineBenchmark? bench)
    {
        if (bench is null || bench.DiskWriteBytesPerSecond <= 0 || bytes <= 0) return null;
        return About(EngineDiagnostics.Estimate(bytes, method, zeroFinish, verify, bench));
    }

    /// <summary>A rough duration: "under a second", "about 4 min 2 s", "more than 99 days".</summary>
    public static string About(TimeSpan t) =>
        t.TotalSeconds < 1 ? "under a second" : t.TotalDays > 99 ? "more than 99 days" : "about " + Format.Duration(t);
}
