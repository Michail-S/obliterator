using System.Security.Cryptography;
using Obliterator.Core;
using Xunit;

namespace Obliterator.Tests;

public class MaintenanceTests
{
    [Fact]
    public void RandomHealth_passes_for_the_os_generator()
    {
        var r = RandomHealth.Run();
        Assert.True(r.Passed, $"failed {r.FailedSamples}/{r.Samples}, chi² {r.ChiSquare:0.0}");
    }

    [Fact]
    public void RandomHealth_fails_a_stuck_generator()
    {
        Assert.False(RandomHealth.Run(16, b => b.Clear()).Passed);
        Assert.False(RandomHealth.Run(16, b => b.Fill(0xAA)).Passed); // balanced bits, but no randomness
    }

    [Fact]
    public void RandomHealth_fails_a_counter()
    {
        // A byte counter has balanced bits and plausible runs, so it gets past the per-sample FIPS tests;
        // its byte histogram is perfectly flat, though, and the chi-square check rejects that.
        var r = RandomHealth.Run(16, b => { for (int i = 0; i < b.Length; i++) b[i] = (byte)i; });
        Assert.False(r.Passed);
        Assert.True(r.ChiSquare < 170, $"chi² {r.ChiSquare:0.0}");
    }

    [Fact]
    public void Fips_sample_accepts_random_and_rejects_zero()
    {
        var sample = new byte[2500];
        int passed = 0;
        for (int i = 0; i < 20; i++)
        {
            RandomNumberGenerator.Fill(sample);
            if (RandomHealth.Fips140Sample(sample)) passed++;
        }
        Assert.True(passed >= 18, $"{passed}/20 random samples passed");
        Assert.False(RandomHealth.Fips140Sample(new byte[2500]));
    }

    [Fact]
    public void CleanLeftovers_removes_only_old_leftovers()
    {
        string root = Path.Combine(Path.GetTempPath(), "obliterator-cleantest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var old = DateTime.UtcNow.AddHours(-2);

            string staleFill = Path.Combine(root, ".obliterator-free-stale");
            Directory.CreateDirectory(staleFill);
            string staleChunk = Path.Combine(staleFill, "chunk0");
            File.WriteAllBytes(staleChunk, new byte[4096]);
            File.SetLastWriteTimeUtc(staleChunk, old);
            Directory.SetLastWriteTimeUtc(staleFill, old);

            string liveFill = Path.Combine(root, ".obliterator-free-live");   // a wipe still running
            Directory.CreateDirectory(liveFill);
            File.WriteAllBytes(Path.Combine(liveFill, "chunk0"), new byte[100]);

            string staleBench = Path.Combine(root, "obliterator-bench-abc.tmp");
            File.WriteAllBytes(staleBench, new byte[10]);
            File.SetLastWriteTimeUtc(staleBench, old);

            string unrelated = Path.Combine(root, "holiday.jpg");
            File.WriteAllBytes(unrelated, new byte[10]);
            File.SetLastWriteTimeUtc(unrelated, old);

            string extra = Path.Combine(root, "Obliterator.exe.old");
            File.WriteAllBytes(extra, new byte[20]);
            File.SetLastWriteTimeUtc(extra, old);

            var result = Maintenance.CleanLeftovers([root], [extra], TimeSpan.FromMinutes(15));

            Assert.Equal(3, result.Items);
            Assert.Equal(4096 + 10 + 20, result.Bytes);
            Assert.False(Directory.Exists(staleFill));
            Assert.False(File.Exists(staleBench));
            Assert.False(File.Exists(extra));
            Assert.True(Directory.Exists(liveFill));
            Assert.True(File.Exists(unrelated));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Sha256_matches_the_framework_hash()
    {
        string file = Path.GetTempFileName();
        try
        {
            var data = RandomNumberGenerator.GetBytes(3 << 20);
            await File.WriteAllBytesAsync(file, data);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), await Maintenance.Sha256Async(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void SyncFolders_matches_the_folder_and_its_children_only()
    {
        string root = Path.Combine(Path.GetTempPath(), "Cloud");
        var folders = new[] { new SyncFolders.SyncFolder("OneDrive", root + Path.DirectorySeparatorChar) };

        Assert.NotNull(SyncFolders.Containing(root, folders));
        Assert.NotNull(SyncFolders.Containing(Path.Combine(root, "a", "b.txt"), folders));
        Assert.Null(SyncFolders.Containing(root + "Backup", folders));          // sibling with the same prefix
        Assert.Null(SyncFolders.Containing(Path.GetTempPath(), folders));

        // A sync root at a drive root (e.g. a virtual "G:\" drive) contains everything on it.
        string driveRoot = Path.GetPathRoot(Path.GetTempPath())!;
        var rootFolder = new[] { new SyncFolders.SyncFolder("Drive", driveRoot) };
        Assert.NotNull(SyncFolders.Containing(Path.Combine(driveRoot, "a", "b.txt"), rootFolder));
    }

    [Fact]
    public void SyncFolders_detect_returns_existing_folders()
    {
        foreach (var f in SyncFolders.Detect())
            Assert.True(Directory.Exists(f.Path), f.Path);
    }
}
