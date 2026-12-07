using Obliterator.Core.Integration;
using Xunit;

namespace Obliterator.Tests;

public class InstallOfferTests
{
    private static InstallOffer Decide(bool fromInstall = false, bool declined = false, bool installed = false,
        string? installedVersion = null, string running = "1.2.0") =>
        InstallOffer.Decide(fromInstall, declined, installed, installedVersion, running);

    [Fact]
    public void FreshDownload_OffersToInstall() =>
        Assert.Equal(InstallOfferKind.Install, Decide().Kind);

    [Fact]
    public void RunningTheInstalledCopy_OffersNothing() =>
        Assert.Equal(InstallOfferKind.None, Decide(fromInstall: true, installed: true, installedVersion: "1.2.0").Kind);

    [Fact]
    public void DeclinedForThisCopy_OffersNothing()
    {
        Assert.Equal(InstallOfferKind.None, Decide(declined: true).Kind);
        Assert.Equal(InstallOfferKind.None, Decide(declined: true, installed: true, installedVersion: "1.0.0").Kind);
    }

    [Fact]
    public void OlderInstalled_OffersUpdate()
    {
        var offer = Decide(installed: true, installedVersion: "1.1.9");
        Assert.Equal(InstallOfferKind.Update, offer.Kind);
        Assert.Equal("1.1.9", offer.InstalledVersion);
        Assert.Equal("1.2.0", offer.RunningVersion);
    }

    [Fact]
    public void InstalledWithoutAVersion_OffersUpdate() =>
        // Installed by a build that didn't record its version yet: can't tell, so replace it.
        Assert.Equal(InstallOfferKind.Update, Decide(installed: true, installedVersion: null).Kind);

    [Fact]
    public void SameVersionInstalled_OpensTheInstalledCopy()
    {
        var offer = Decide(installed: true, installedVersion: "1.2.0");
        Assert.Equal(InstallOfferKind.OpenInstalled, offer.Kind);
        Assert.False(offer.InstalledIsNewer);
    }

    [Fact]
    public void NewerInstalled_OpensTheInstalledCopyInsteadOfDowngrading()
    {
        var offer = Decide(installed: true, installedVersion: "1.3.0");
        Assert.Equal(InstallOfferKind.OpenInstalled, offer.Kind);
        Assert.True(offer.InstalledIsNewer);
    }

    [Theory]
    [InlineData("1.10.0", "1.9.2", 1)]  // numeric, not alphabetical
    [InlineData("1.2", "1.2.0", 0)]     // missing parts count as zero
    [InlineData("v2.0.0", "2.0.0", 0)]  // tag-style prefix
    [InlineData("1.2.0-beta.1", "1.2.0", 0)]
    [InlineData("1.2.0+abc123", "1.2.0", 0)]
    [InlineData("0.9.9", "1.0.0", -1)]
    public void Compare_ReadsVersionsLikePeopleDo(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(InstallOffer.Compare(a, b)!.Value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    public void Compare_IsUnknownForUnreadableVersions(string? version) =>
        Assert.Null(InstallOffer.Compare(version, "1.0.0"));
}
