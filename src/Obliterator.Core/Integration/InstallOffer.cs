namespace Obliterator.Core.Integration;

public enum InstallOfferKind
{
    /// <summary>Running from the install location, or the user chose to keep running this copy as it is.</summary>
    None,
    /// <summary>Nothing is installed yet.</summary>
    Install,
    /// <summary>An older copy is installed, or one whose version can't be read: replace it with this one.</summary>
    Update,
    /// <summary>The same or a newer version is installed: open that one rather than this copy.</summary>
    OpenInstalled,
}

/// <summary>
/// What to offer when Obliterator starts from somewhere other than its install location, which in practice
/// means the file the user just downloaded (or extracted).
/// </summary>
public sealed record InstallOffer(InstallOfferKind Kind, string RunningVersion, string? InstalledVersion)
{
    /// <summary>For <see cref="InstallOfferKind.OpenInstalled"/>: the installed copy is newer than this one.</summary>
    public bool InstalledIsNewer => Compare(InstalledVersion, RunningVersion) > 0;

    /// <param name="declined">The user already chose to run this particular copy without installing it.</param>
    public static InstallOffer Decide(bool runningFromInstall, bool declined, bool isInstalled,
        string? installedVersion, string runningVersion)
    {
        InstallOfferKind kind;
        if (runningFromInstall || declined) kind = InstallOfferKind.None;
        else if (!isInstalled) kind = InstallOfferKind.Install;
        // Copies installed before the version was recorded can't be compared; replacing them is the safe bet.
        else kind = Compare(runningVersion, installedVersion) is null or > 0 ? InstallOfferKind.Update : InstallOfferKind.OpenInstalled;
        return new InstallOffer(kind, runningVersion, installedVersion);
    }

    /// <summary>
    /// Compares two versions numerically ("1.10.0" is newer than "1.9.2"). Pre-release and build suffixes
    /// ("-beta.1", "+abc123") are ignored, so "1.2.0-beta" equals "1.2.0". Null when either can't be read.
    /// </summary>
    internal static int? Compare(string? a, string? b) =>
        TryParse(a) is { } x && TryParse(b) is { } y ? x.CompareTo(y) : null;

    internal static Version? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string v = text.Trim();
        if (v.StartsWith('v') || v.StartsWith('V')) v = v[1..];
        int suffix = v.IndexOfAny(['-', '+']);
        if (suffix >= 0) v = v[..suffix];
        if (!Version.TryParse(v, out var parsed)) return null;
        // Version treats missing parts as -1, which would make "1.2" older than "1.2.0".
        return new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
    }
}
