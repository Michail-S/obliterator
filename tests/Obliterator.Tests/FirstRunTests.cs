using Obliterator.Core;
using Obliterator.Core.Settings;
using Obliterator.Core.Trash;
using Xunit;

namespace Obliterator.Tests;

public class FirstRunTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ChoicesFromSettings_ChangeNothing()
    {
        var lastRun = Now.AddHours(-5);
        var s = new AppSettings
        {
            MethodId = "dod3", Verify = false, TrashMode = TrashMode.Interval,
            TrashAmount = 3, TrashUnit = TimeUnitKind.Hours, LastIntervalRunUtc = lastRun,
        };

        FirstRunChoices.From(s).ApplyTo(s, Now);

        Assert.Equal("dod3", s.MethodId);
        Assert.False(s.Verify);
        Assert.Equal(TrashMode.Interval, s.TrashMode);
        Assert.Equal(3, s.TrashAmount);
        Assert.Equal(TimeUnitKind.Hours, s.TrashUnit);
        Assert.Equal(lastRun, s.LastIntervalRunUtc); // staying on a schedule must not restart its clock
    }

    [Fact]
    public void GracePeriod_SetsLevelVerifyAndAge()
    {
        var s = new AppSettings();

        new FirstRunChoices("randzero", Verify: false, TrashMode.OlderThan, 14, TimeUnitKind.Days).ApplyTo(s, Now);

        Assert.Equal("randzero", s.MethodId);
        Assert.False(s.Verify);
        Assert.Equal(TrashMode.OlderThan, s.TrashMode);
        Assert.Equal(14, s.TrashAmount);
        Assert.Equal(TimeUnitKind.Days, s.TrashUnit);
    }

    [Theory]
    [InlineData(TrashMode.Off)]
    [InlineData(TrashMode.Instant)]
    public void ModesWithoutAnAge_KeepTheStoredAge(TrashMode mode)
    {
        var s = new AppSettings { TrashAmount = 12, TrashUnit = TimeUnitKind.Hours };

        new FirstRunChoices("nist", Verify: true, mode, 1, TimeUnitKind.Days).ApplyTo(s, Now);

        Assert.Equal(12, s.TrashAmount);
        Assert.Equal(TimeUnitKind.Hours, s.TrashUnit);
    }

    [Fact]
    public void SwitchingToInstant_StartsFromNow_SoItemsAlreadyInTheBinAreLeftAlone()
    {
        var s = new AppSettings { TrashMode = TrashMode.Off };

        new FirstRunChoices("nist", true, TrashMode.Instant, 7, TimeUnitKind.Days).ApplyTo(s, Now);

        Assert.Equal(TrashMode.Instant, s.TrashMode);
        Assert.Equal(Now, s.InstantModeSinceUtc);
    }

    [Fact]
    public void StayingInInstant_KeepsWhenItWasSwitchedOn()
    {
        var since = Now.AddDays(-30);
        var s = new AppSettings { TrashMode = TrashMode.Instant, InstantModeSinceUtc = since };

        new FirstRunChoices("nist", true, TrashMode.Instant, 7, TimeUnitKind.Days).ApplyTo(s, Now);

        Assert.Equal(since, s.InstantModeSinceUtc);
    }

    [Fact]
    public void UnknownMethod_FallsBackToTheDefault()
    {
        var s = new AppSettings { MethodId = "dod3" };

        new FirstRunChoices("no-such-method", true, TrashMode.Off, 7, TimeUnitKind.Days).ApplyTo(s, Now);

        Assert.Equal(WipeMethods.Default.Id, s.MethodId);
    }

    [Fact]
    public void OlderThan_PicksOnlyItemsPastTheGracePeriod()
    {
        TrashItem Item(string name, DateTime? deleted) => new(name, null, null, deleted, 1);
        var items = new[]
        {
            Item("old", Now.AddDays(-8)),
            Item("exactly-due", Now.AddDays(-7)),
            Item("recent", Now.AddDays(-6)),
            Item("unknown-age", null),
        };

        var due = TrashAutopilot.OlderThan(items, TimeSpan.FromDays(7), Now).Select(i => i.DataPath);

        Assert.Equal(["old", "exactly-due"], due);
    }
}
