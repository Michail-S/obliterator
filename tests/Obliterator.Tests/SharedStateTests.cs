using Obliterator.Core;
using Obliterator.Core.Settings;
using Obliterator.Core.Trash;
using Xunit;

namespace Obliterator.Tests;

/// <summary>What the desktop app and the command line share: settings, the autopilot's run lock, instance names.</summary>
public class SharedStateTests
{
    [Fact]
    public void Autopilot_run_lock_is_exclusive_and_released_on_dispose()
    {
        using var dir = new TempDir();
        Assert.True(TrashAutopilot.TryLockRun(dir.Path, out var first));
        Assert.NotNull(first);
        Assert.False(TrashAutopilot.TryLockRun(dir.Path, out var second));
        Assert.Null(second);
        first!.Dispose();
        Assert.True(TrashAutopilot.TryLockRun(dir.Path, out var third));
        third?.Dispose();
    }

    [Fact]
    public void Autopilot_run_lock_does_not_block_when_the_folder_is_unusable()
    {
        // No lock file can be made there; running unlocked beats never running.
        string missing = Path.Combine(Path.GetTempPath(), "obliterator-missing-" + Guid.NewGuid().ToString("N"), "deeper");
        Assert.True(TrashAutopilot.TryLockRun(missing, out var held));
        Assert.Null(held);
    }

    [Theory]
    [InlineData("nfs4", true)]
    [InlineData("cifs", true)]
    [InlineData("fuse.sshfs", true)]
    [InlineData("fuse", true)]
    [InlineData("ext4", false)]
    [InlineData("btrfs", false)]
    [InlineData("tmpfs", false)]
    [InlineData("fuseblk", false)]
    public void Network_file_systems_are_recognised(string type, bool remote)
    {
        Assert.Equal(remote, FreedesktopTrash.IsRemote(type));
    }

    [Fact]
    public void Save_reports_failure_instead_of_throwing()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Path);
        Assert.True(store.Update(s => s.MethodId = "dod3"));
        // A folder where the settings file should be makes every write fail.
        File.Delete(store.SettingsPath);
        Directory.CreateDirectory(store.SettingsPath);
        Assert.False(store.Update(s => s.MethodId = "zero"));
    }

    [Fact]
    public void Instance_names_are_per_user_and_stable()
    {
        Assert.Equal(16, UserScope.Id.Length);
        Assert.Matches("^[0-9A-F]+$", UserScope.Id);
        Assert.EndsWith(UserScope.Id, UserScope.DesktopMutexName);
        Assert.DoesNotContain(Environment.UserName, UserScope.DesktopPipeName, StringComparison.OrdinalIgnoreCase);
    }
}
