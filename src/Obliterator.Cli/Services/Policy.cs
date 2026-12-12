using Obliterator.Core.Settings;

namespace Obliterator.Cli.Services;

/// <summary>Plain-words description of the trash autopilot setting.</summary>
internal static class Policy
{
    public static string Describe(AppSettings s) => s.TrashMode switch
    {
        TrashMode.Instant => "shred everything as soon as it is deleted",
        TrashMode.OlderThan => $"shred items deleted more than {Ages.Format(s.TrashAmount, s.TrashUnit)} ago",
        TrashMode.Interval => $"empty the {Product.BinName} every {Ages.Format(s.TrashAmount, s.TrashUnit)}",
        _ => "off",
    };

    /// <summary>"off", "instant", "older than 7 days", "every 12 hours".</summary>
    public static string Short(AppSettings s) => s.TrashMode switch
    {
        TrashMode.Instant => "instant",
        TrashMode.OlderThan => "older than " + Ages.Format(s.TrashAmount, s.TrashUnit),
        TrashMode.Interval => "every " + Ages.Format(s.TrashAmount, s.TrashUnit),
        _ => "off",
    };

    /// <summary>The setting as it is written on the command line: "off", "instant", "older-than 7d", "every 12h".</summary>
    public static string Command(AppSettings s) => s.TrashMode switch
    {
        TrashMode.Instant => "instant",
        TrashMode.OlderThan => "older-than " + Ages.Compact(s.TrashAmount, s.TrashUnit),
        TrashMode.Interval => "every " + Ages.Compact(s.TrashAmount, s.TrashUnit),
        _ => "off",
    };
}
