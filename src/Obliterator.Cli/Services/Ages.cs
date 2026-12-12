using System.Globalization;
using Obliterator.Core.Settings;

namespace Obliterator.Cli.Services;

/// <summary>Ages and intervals as typed on the command line: "30m", "12h", "7d", "2w", "7 days".</summary>
internal static class Ages
{
    /// <summary>The largest amount the settings accept (the desktop app's limit too).</summary>
    public const int MaxAmount = 10_000;

    public static bool TryParse(string? text, out int amount, out TimeUnitKind unit, out string error)
    {
        amount = 0;
        unit = TimeUnitKind.Days;
        error = "";
        string s = (text ?? "").Trim().ToLowerInvariant().Replace(" ", "", StringComparison.Ordinal);
        int digits = 0;
        while (digits < s.Length && char.IsAsciiDigit(s[digits])) digits++;
        if (digits == 0 || !long.TryParse(s.AsSpan(0, digits), NumberStyles.None, CultureInfo.InvariantCulture, out long n))
        {
            error = $"'{text}' isn't an age. Use a number and a unit, such as 30m, 12h, 7d or 2w.";
            return false;
        }
        string suffix = s[digits..];
        long value = n;
        switch (suffix)
        {
            case "m" or "min" or "mins" or "minute" or "minutes": unit = TimeUnitKind.Minutes; break;
            case "h" or "hr" or "hrs" or "hour" or "hours": unit = TimeUnitKind.Hours; break;
            case "d" or "day" or "days": unit = TimeUnitKind.Days; break;
            case "w" or "week" or "weeks": unit = TimeUnitKind.Days; value = n * 7; break;
            case "":
                error = $"'{text}' needs a unit: m (minutes), h (hours), d (days) or w (weeks).";
                return false;
            default:
                error = $"Unknown unit '{suffix}' in '{text}'. Use m, h, d or w.";
                return false;
        }
        if (value < 1 || value > MaxAmount)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"'{text}' is out of range: use 1 to {MaxAmount:N0} {Unit(unit, 2)}.");
            return false;
        }
        amount = (int)value;
        return true;
    }

    /// <summary>"1 day", "12 hours".</summary>
    public static string Format(int amount, TimeUnitKind unit) =>
        amount.ToString("N0", CultureInfo.InvariantCulture) + " " + Unit(unit, amount);

    /// <summary>The compact form TryParse accepts back: "12h".</summary>
    public static string Compact(int amount, TimeUnitKind unit) =>
        amount.ToString(CultureInfo.InvariantCulture) + unit switch { TimeUnitKind.Minutes => "m", TimeUnitKind.Hours => "h", _ => "d" };

    private static string Unit(TimeUnitKind unit, long amount) => (unit, amount == 1) switch
    {
        (TimeUnitKind.Minutes, true) => "minute",
        (TimeUnitKind.Minutes, false) => "minutes",
        (TimeUnitKind.Hours, true) => "hour",
        (TimeUnitKind.Hours, false) => "hours",
        (_, true) => "day",
        _ => "days",
    };
}
