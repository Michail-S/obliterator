using Obliterator.Core.Settings;
using Xunit;

namespace Obliterator.Tests;

public class SettingsTests
{
    [Fact]
    public void Settings_RoundTripThroughDisk()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Path);
        store.Update(s => { s.MethodId = "dod3"; s.TrashMode = TrashMode.OlderThan; s.TrashAmount = 3; s.ShowSplash = false; });

        var reloaded = new SettingsStore(dir.Path).Settings;

        Assert.Equal("dod3", reloaded.MethodId);
        Assert.Equal(TrashMode.OlderThan, reloaded.TrashMode);
        Assert.Equal(3, reloaded.TrashAmount);
        Assert.False(reloaded.ShowSplash);
    }

    [Fact]
    public void UnknownFields_AreIgnored_AndTheRestIsKept()
    {
        using var dir = new TempDir();
        dir.File("settings.json", """{ "methodId": "dod3", "someRemovedOption": "x", "verify": false }""");

        var s = new SettingsStore(dir.Path).Settings;

        Assert.Equal("dod3", s.MethodId);
        Assert.False(s.Verify);
    }

    [Fact]
    public void CorruptFile_FallsBackToDefaults()
    {
        using var dir = new TempDir();
        dir.File("settings.json", "{ not json");

        var s = new SettingsStore(dir.Path).Settings;

        Assert.Equal(new AppSettings().MethodId, s.MethodId);
        Assert.True(s.ShowSplash);
    }

    [Fact]
    public void Activity_KeepsTotalsAndCapsRecentEntries()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Path);
        for (int i = 0; i < 60; i++)
            store.Record(new ActivityEntry { WhenUtc = DateTime.UtcNow, Source = "test", Files = 1, Bytes = 10 });

        var log = new SettingsStore(dir.Path).Activity;

        Assert.Equal(600, log.TotalBytes);
        Assert.Equal(60, log.TotalFiles);
        Assert.Equal(50, log.Recent.Count);
    }
}
