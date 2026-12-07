using System.Text;
using Obliterator.Core;
using Obliterator.Core.Trash;
using Xunit;

namespace Obliterator.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "obliterator-test-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name, string content)
    {
        string p = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, content);
        return p;
    }
    public string File(string name, byte[] content)
    {
        string p = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllBytes(p, content);
        return p;
    }
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}

public class WipeMethodTests
{
    [Fact]
    public void Gutmann_has_35_passes_with_27_fixed_patterns_in_the_middle()
    {
        var passes = WipeMethods.Gutmann.CreatePasses();
        Assert.Equal(35, passes.Count);
        Assert.All(passes.Take(4), p => Assert.True(p.IsRandom));
        Assert.All(passes.Skip(31), p => Assert.True(p.IsRandom));
        var middle = passes.Skip(4).Take(27).ToList();
        Assert.All(middle, p => Assert.False(p.IsRandom));
        // Same multiset of patterns as the canonical table, just shuffled.
        var expected = WipeMethods.GutmannPatterns.Select(Convert.ToHexString).OrderBy(x => x).ToList();
        var actual = middle.Select(p => Convert.ToHexString(p.Pattern!)).OrderBy(x => x).ToList();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Every_method_declares_its_real_pass_count()
    {
        foreach (var m in WipeMethods.All)
            Assert.Equal(m.PassCount, m.CreatePasses().Count);
    }

    [Fact]
    public void DoD_ECE_uses_complements()
    {
        var p = WipeMethods.Dod7.CreatePasses();
        Assert.Equal(7, p.Count);
        Assert.Equal((byte)~p[0].Pattern![0], p[1].Pattern![0]);
        Assert.Equal((byte)~p[4].Pattern![0], p[5].Pattern![0]);
        Assert.True(p[2].IsRandom && p[6].IsRandom);
    }

    [Fact]
    public void Zero_finish_adds_a_zero_pass_only_when_needed()
    {
        Assert.Equal(2, WipeMethods.PassesFor(WipeMethods.Nist, zeroFinish: true).Count);
        Assert.True(WipeMethods.PassesFor(WipeMethods.Nist, true)[^1].IsZero);
        Assert.Single(WipeMethods.PassesFor(WipeMethods.Zero, true));
        Assert.Equal(2, WipeMethods.PassesFor(WipeMethods.RandomZero, true).Count);
        foreach (var m in WipeMethods.All)
            foreach (var z in new[] { false, true })
                Assert.Equal(WipeMethods.PassCountFor(m, z), WipeMethods.PassesFor(m, z).Count);
    }

    [Fact]
    public void Levels_are_ordered_and_unique_ids()
    {
        Assert.Equal(WipeMethods.All.Count, WipeMethods.All.Select(m => m.Id).Distinct().Count());
        Assert.True(WipeMethods.All.Zip(WipeMethods.All.Skip(1)).All(t => t.First.Level <= t.Second.Level));
        Assert.Same(WipeMethods.Nist, WipeMethods.FromId("unknown"));
    }
}

public class ShredderTests
{
    private static ShredOptions Keep(WipeMethod m, bool zero = false) =>
        new() { Method = m, DeleteAfterWipe = false, Verify = true, ZeroFinish = zero };

    [Theory]
    [InlineData(10)]
    [InlineData(700)]
    [InlineData(5000)]
    [InlineData(3 * 1024 * 1024 + 17)]
    public async Task Kept_file_is_truncated_after_the_overwrite(int size)
    {
        using var dir = new TempDir();
        string f = dir.File("secret.bin", Enumerable.Repeat((byte)0xAB, size).ToArray());
        var report = await new Shredder().ShredAsync([f], Keep(WipeMethods.Zero));
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        // The overwritten clusters are released by truncating to 0 bytes; the overwrite itself is
        // checked in Every_original_byte_and_the_cluster_slack_is_overwritten.
        Assert.Equal(0, new FileInfo(f).Length);
        Assert.Equal(1, report.FilesShredded);
    }

    [Theory]
    [InlineData("zero", 100)]
    [InlineData("zero", 10_000)]
    [InlineData("dod3", 10_000)]
    [InlineData("randzero", 2_000_000)]
    [InlineData("nist", 4_000_001)]
    [InlineData("gutmann", 50_000)]
    public async Task Every_original_byte_and_the_cluster_slack_is_overwritten(string method, int size)
    {
        using var dir = new TempDir();
        string f = dir.File("a.bin", Enumerable.Repeat((byte)0xAB, size).ToArray());
        var options = Keep(WipeMethods.FromId(method)) with { SkipTruncateForTests = true };
        var report = await new Shredder().ShredAsync([f], options);
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        Assert.Empty(report.Issues);

        byte[] after = File.ReadAllBytes(f);
        Assert.True(after.Length >= size, "the whole original length must be covered");
        Assert.Equal(0, after.Length % 512); // rounded up to the cluster: the slack after EOF is overwritten too

        var last = WipeMethods.FromId(method).CreatePasses()[^1];
        if (last.IsZero)
            Assert.All(after, b => Assert.Equal(0, b));
        else
        {
            // Random final pass: no long run of the original byte can survive.
            int run = 0, maxRun = 0;
            foreach (var b in after) { run = b == 0xAB ? run + 1 : 0; maxRun = Math.Max(maxRun, run); }
            Assert.True(maxRun < 8, $"found a run of {maxRun} original bytes");
        }
    }

    [Fact]
    public async Task Deletes_file_and_leaves_no_renamed_copy()
    {
        using var dir = new TempDir();
        string f = dir.File("very-secret-name.docx", "hello");
        var report = await new Shredder().ShredAsync([f], new ShredOptions());
        Assert.True(report.Success);
        Assert.False(File.Exists(f));
        Assert.Empty(Directory.EnumerateFileSystemEntries(dir.Path));
    }

    [Fact]
    public void Name_is_replaced_with_a_one_character_name_before_deletion()
    {
        using var dir = new TempDir();
        string f = dir.File("very-secret-name.docx", "hello");
        var report = new ShredReport();
        string final = FileWiper.ObfuscateName(f, passes: 3, isDirectory: false, report);
        Assert.Empty(report.Issues);
        Assert.False(File.Exists(f));
        Assert.True(File.Exists(final));
        Assert.Equal(1, Path.GetFileName(final).Length);
        Assert.Equal(Path.GetDirectoryName(f), Path.GetDirectoryName(final));
    }

    [Fact]
    public async Task Shreds_nested_folders_post_order()
    {
        using var dir = new TempDir();
        string root = Path.Combine(dir.Path, "tree");
        dir.File("tree/a.txt", "a");
        dir.File("tree/sub/b.txt", "bb");
        dir.File("tree/sub/deeper/c.txt", new string('c', 70_000));
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        var report = await new Shredder().ShredAsync([root], new ShredOptions { Method = WipeMethods.Nist });
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        Assert.False(Directory.Exists(root));
        Assert.Equal(3, report.FilesShredded);
        Assert.Equal(4, report.DirectoriesRemoved);
    }

    [Fact]
    public async Task Readonly_files_are_shredded()
    {
        using var dir = new TempDir();
        string f = dir.File("ro.txt", "readonly");
        File.SetAttributes(f, FileAttributes.ReadOnly);
        var report = await new Shredder().ShredAsync([f], new ShredOptions());
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        Assert.False(File.Exists(f));
    }

    [Fact]
    public async Task Never_follows_a_symlink_out_of_the_tree()
    {
        using var dir = new TempDir();
        using var outside = new TempDir();
        string precious = outside.File("precious.txt", "do not touch");
        string tree = Path.Combine(dir.Path, "tree");
        Directory.CreateDirectory(tree);
        try
        {
            File.CreateSymbolicLink(Path.Combine(tree, "link.txt"), precious);
            Directory.CreateSymbolicLink(Path.Combine(tree, "dirlink"), outside.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // symlink creation needs Developer Mode/admin on Windows; skip.
        }
        var report = await new Shredder().ShredAsync([tree], new ShredOptions());
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        Assert.False(Directory.Exists(tree));
        Assert.True(File.Exists(precious));
        Assert.Equal("do not touch", File.ReadAllText(precious));
    }

    [Fact]
    public async Task Junction_target_survives()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        using var outside = new TempDir();
        string precious = outside.File("precious.txt", "keep me");
        string tree = Path.Combine(dir.Path, "tree");
        Directory.CreateDirectory(tree);
        string junction = Path.Combine(tree, "junction");
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{outside.Path}\"")
        { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
        System.Diagnostics.Process.Start(psi)!.WaitForExit();
        Assert.True(Directory.Exists(junction));

        var report = await new Shredder().ShredAsync([tree], new ShredOptions());
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        Assert.False(Directory.Exists(tree));
        Assert.Equal("keep me", File.ReadAllText(precious));
    }

    [Fact]
    public async Task Alternate_data_streams_are_wiped_too()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        string f = dir.File("ads.txt", "main");
        File.WriteAllText(f + ":hidden", new string('H', 5000));
        Assert.Equal(5000, File.ReadAllText(f + ":hidden").Length);
        var report = await new Shredder().ShredAsync([f], Keep(WipeMethods.Zero) with { SkipTruncateForTests = true });
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        byte[] hidden = File.ReadAllBytes(f + ":hidden");
        Assert.True(hidden.Length >= 5000, "the whole stream must be covered");
        Assert.All(hidden, b => Assert.Equal(0, b));
    }

    [Fact]
    public async Task Overlapping_inputs_are_shredded_once()
    {
        using var dir = new TempDir();
        string root = Path.Combine(dir.Path, "tree");
        string inner = dir.File("tree/a.txt", "a");
        dir.File("tree/sub/b.txt", "b");
        var report = await new Shredder().ShredAsync(
            [inner, root, Path.Combine(root, "sub"), root + Path.DirectorySeparatorChar], new ShredOptions());
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        Assert.Equal(2, report.FilesShredded);
        Assert.Equal(2, report.DirectoriesRemoved);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task Hard_linked_files_are_unlinked_without_destroying_the_other_link()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        string f = dir.File("orig.txt", "shared data");
        string link = Path.Combine(dir.Path, "link.txt");
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /H \"{link}\" \"{f}\"")
        { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
        System.Diagnostics.Process.Start(psi)!.WaitForExit();
        if (!File.Exists(link)) return;

        var report = await new Shredder().ShredAsync([f], new ShredOptions());
        Assert.False(File.Exists(f));
        Assert.Equal("shared data", File.ReadAllText(link));
        Assert.Contains(report.Issues, i => i.Kind == IssueKind.Warning && i.Message.Contains("hard link"));
    }

    [Fact]
    public async Task Locked_file_is_reported_not_crashed()
    {
        using var dir = new TempDir();
        string f = dir.File("locked.txt", "busy");
        using (new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var report = await new Shredder().ShredAsync([f], new ShredOptions());
            if (OperatingSystem.IsWindows())
            {
                Assert.False(report.Success);
                Assert.Single(report.Issues);
                Assert.True(File.Exists(f));
            }
        }
    }

    [Fact]
    public async Task Cancellation_stops_cleanly()
    {
        using var dir = new TempDir();
        string f = dir.File("big.bin", new byte[64 * 1024 * 1024]);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        var report = await new Shredder().ShredAsync([f], new ShredOptions { Method = WipeMethods.Gutmann }, null, cts.Token);
        Assert.True(report.Cancelled);
    }

    [Fact]
    public async Task Progress_reaches_completion()
    {
        using var dir = new TempDir();
        for (int i = 0; i < 20; i++) dir.File($"f{i}.txt", new string('x', 1000 * (i + 1)));
        ShredProgress last = default;
        var progress = new SyncProgress<ShredProgress>(p => last = p);
        var report = await new Shredder().ShredAsync([dir.Path + Path.DirectorySeparatorChar + "f0.txt", .. Enumerable.Range(1, 19).Select(i => Path.Combine(dir.Path, $"f{i}.txt"))],
            new ShredOptions(), progress);
        Assert.True(report.Success);
        Assert.Equal(last.ItemsTotal, last.ItemsDone);
        Assert.Equal(1.0, last.Fraction, 3);
    }

    [Fact]
    public async Task Protected_paths_are_refused()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "/";
        var report = await new Shredder().ShredAsync([home, sysRoot], new ShredOptions());
        Assert.Equal(2, report.ErrorCount);
        Assert.True(Directory.Exists(home));
    }

    private sealed class SyncProgress<T>(Action<T> a) : IProgress<T> { public void Report(T v) => a(v); }
}

public class PathGuardTests
{
    [Fact]
    public void Roots_home_and_system_folders_are_protected()
    {
        Assert.NotNull(PathGuard.GetProtectionReason(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        // Environment.SystemDirectory is empty on Linux.
        Assert.NotNull(PathGuard.GetProtectionReason(OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory)! : "/"));
        if (OperatingSystem.IsWindows())
        {
            Assert.NotNull(PathGuard.GetProtectionReason(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
            Assert.NotNull(PathGuard.GetProtectionReason(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "drivers")));
            Assert.NotNull(PathGuard.GetProtectionReason(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        }
        else
        {
            Assert.NotNull(PathGuard.GetProtectionReason("/etc/passwd"));
            Assert.NotNull(PathGuard.GetProtectionReason("/usr"));
        }
    }

    [Fact]
    public void Ordinary_user_files_are_allowed()
    {
        string docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "x", "file.txt");
        Assert.Null(PathGuard.GetProtectionReason(docs));
        Assert.Null(PathGuard.GetProtectionReason(Path.Combine(Path.GetTempPath(), "a.txt")));
    }

    [Fact]
    public void Ancestor_check_is_segment_aware()
    {
        string a = OperatingSystem.IsWindows() ? @"C:\data" : "/data";
        string b = OperatingSystem.IsWindows() ? @"C:\database\x" : "/database/x";
        string c = OperatingSystem.IsWindows() ? @"C:\data\x" : "/data/x";
        Assert.False(PathGuard.IsAncestor(a, b));
        Assert.True(PathGuard.IsAncestor(a, c));
        Assert.False(PathGuard.IsAncestor(a, a));
    }

    [Fact]
    public void Protected_folders_reached_through_a_link_are_refused()
    {
        string system = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : "/etc";
        if (!Directory.Exists(system)) return;
        using var dir = new TempDir();
        string link = Path.Combine(dir.Path, "link");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // A junction needs no special privilege, unlike a directory symlink.
                var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{system}\"")
                { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
                System.Diagnostics.Process.Start(psi)!.WaitForExit();
            }
            else
            {
                Directory.CreateSymbolicLink(link, system);
            }
            if (!Directory.Exists(link)) return;

            Assert.NotNull(PathGuard.GetProtectionReason(Path.Combine(link, "some-file")));
            // The link itself is only ever unlinked, never followed, so removing it is allowed.
            Assert.Null(PathGuard.GetProtectionReason(link));
        }
        finally
        {
            // Non-recursive: removes the link only.
            try { if (Directory.Exists(link)) Directory.Delete(link, recursive: false); } catch { }
        }
    }
}

public class TrashTests
{
    private static byte[] MakeInfoV2(string original, long size, DateTime deletedUtc)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(2L);
        w.Write(size);
        w.Write(deletedUtc.ToFileTimeUtc());
        w.Write(original.Length + 1);
        w.Write(Encoding.Unicode.GetBytes(original + "\0"));
        return ms.ToArray();
    }

    [Fact]
    public void Parses_windows_I_file_v2()
    {
        var when = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        var bytes = MakeInfoV2(@"C:\Users\me\Desktop\plan.docx", 1234, when);
        Assert.True(WindowsRecycleBin.TryParseInfo(bytes, out var path, out var deleted, out var size));
        Assert.Equal(@"C:\Users\me\Desktop\plan.docx", path);
        Assert.Equal(when, deleted);
        Assert.Equal(1234, size);
    }

    [Fact]
    public void Parses_trashinfo()
    {
        string text = "[Trash Info]\nPath=/home/u/My%20Doc.txt\nDeletionDate=2026-12-06T14:03:11\n";
        Assert.True(FreedesktopTrash.TryParseInfo(text, "/home/u/.local/share/Trash", out var path, out var deleted));
        Assert.Equal("/home/u/My Doc.txt", path);
        Assert.NotNull(deleted);
    }

    [Fact]
    public async Task Windows_bin_shreds_content_and_metadata()
    {
        using var dir = new TempDir();
        string bin = Path.Combine(dir.Path, "bin");
        Directory.CreateDirectory(bin);
        var when = DateTime.UtcNow.AddDays(-3);
        dir.File("bin/$RABC123.txt", "content");
        File.WriteAllBytes(Path.Combine(bin, "$IABC123.txt"), MakeInfoV2(@"C:\x\secret.txt", 7, when));
        dir.File("bin/$RDEF456/inner/file.txt", "nested");
        File.WriteAllBytes(Path.Combine(bin, "$IDEF456"), MakeInfoV2(@"C:\x\folder", 6, when));

        var trash = new WindowsRecycleBin("S-1-test", [bin]);
        var items = trash.GetItems();
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.OriginalPath == @"C:\x\secret.txt");

        var report = await trash.ShredAsync(items, new ShredOptions());
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(bin));
    }

    [Fact]
    public async Task Freedesktop_trash_shreds_content_and_info()
    {
        using var dir = new TempDir();
        string root = Path.Combine(dir.Path, "Trash");
        dir.File("Trash/files/doc.txt", "secret");
        dir.File("Trash/info/doc.txt.trashinfo", "[Trash Info]\nPath=/home/u/doc.txt\nDeletionDate=2026-01-01T10:00:00\n");
        dir.File("Trash/directorysizes", "");
        var trash = new FreedesktopTrash([root]);
        var items = trash.GetItems();
        Assert.Single(items);
        var report = await trash.ShredAsync(items, new ShredOptions());
        Assert.True(report.Success, string.Join("; ", report.Issues.Select(i => i.Message)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "files")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "info")));
    }
}
