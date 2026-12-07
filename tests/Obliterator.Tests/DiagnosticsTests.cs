using Obliterator.Core;
using Obliterator.Core.Integration;
using Xunit;

namespace Obliterator.Tests;

public class DiagnosticsTests
{
    [Fact]
    public async Task SelfTest_passes_and_leaves_nothing_behind()
    {
        var before = Directory.GetDirectories(Path.GetTempPath(), "obliterator-selftest-*").ToHashSet();
        var result = await EngineDiagnostics.RunSelfTestAsync();
        Assert.True(result.Passed, result.Summary);
        var after = Directory.GetDirectories(Path.GetTempPath(), "obliterator-selftest-*");
        Assert.All(after, d => Assert.Contains(d, before));
    }

    [Fact]
    public async Task Benchmark_reports_positive_rates_and_cleans_up()
    {
        var bench = await EngineDiagnostics.MeasureThroughputAsync();
        Assert.True(bench.DiskWriteBytesPerSecond > 0);
        Assert.True(bench.RandomBytesPerSecond > 0);
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "obliterator-bench-*.tmp"));
    }

    [Fact]
    public void Estimate_scales_with_passes_and_size()
    {
        var bench = new EngineBenchmark(100e6, 1e9, DateTime.UtcNow);
        var one = EngineDiagnostics.Estimate(1_000_000_000, WipeMethods.Nist, false, false, bench);
        var three = EngineDiagnostics.Estimate(1_000_000_000, WipeMethods.Dod3, false, false, bench);
        var gutmann = EngineDiagnostics.Estimate(1_000_000_000, WipeMethods.Gutmann, false, true, bench);
        Assert.Equal(10, one.TotalSeconds, 3);
        Assert.Equal(30, three.TotalSeconds, 3);
        Assert.True(gutmann > three * 10);
        // A slow generator becomes the bottleneck for random passes only.
        var slowRng = new EngineBenchmark(100e6, 50e6, DateTime.UtcNow);
        Assert.Equal(20, EngineDiagnostics.Estimate(1_000_000_000, WipeMethods.Nist, false, false, slowRng).TotalSeconds, 3);
        Assert.Equal(10, EngineDiagnostics.Estimate(1_000_000_000, WipeMethods.Zero, false, false, slowRng).TotalSeconds, 3);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --shred \"%1\"", false, "C:\\Program Files\\App\\app.exe")]
    [InlineData("\"C:\\x\\app.exe\" --background", false, "C:\\x\\app.exe")]
    [InlineData("exec '/home/u/.local/bin/obliterator' --shred \"$@\"", true, "/home/u/.local/bin/obliterator")]
    [InlineData("\"/opt/my app/sd\" --shred %F", true, "/opt/my app/sd")]
    [InlineData("\"/opt/we\\\"ird/sd\" --shred %F", true, "/opt/we\"ird/sd")]
    [InlineData("/usr/bin/sd --background", true, "/usr/bin/sd")]
    public void ExtractExecutable_parses_registered_commands(string command, bool escapes, string expected) =>
        Assert.Equal(expected, SystemIntegration.ExtractExecutable(command, escapes));

    [Theory]
    [InlineData("/home/u/.local/bin/obliterator")]
    [InlineData("/opt/my app/obliterator")]
    [InlineData("/home/u/100% \"odd\" $HOME `x` back\\slash/obliterator")]
    public void Desktop_entry_exec_round_trips(string exe)
    {
        string line = DesktopEntry.QuoteArgument(exe) + " --shred %F";
        Assert.DoesNotContain("100% ", line); // a lone % would be read as a field code
        Assert.Equal(exe, SystemIntegration.ExtractExecutable(DesktopEntry.UnescapeValue(line), backslashEscapes: true));
    }

    [Fact]
    public void Desktop_entry_exec_follows_the_spec_for_backslashes()
    {
        // The spec's own example: a literal backslash in a quoted argument is written as four.
        Assert.Equal("\"a\\\\\\\\b\"", DesktopEntry.QuoteArgument("a\\b"));
        Assert.Equal("\"\\\\$x\"", DesktopEntry.QuoteArgument("$x"));
    }

    [Fact]
    public void ExtractExecutable_handles_empty_and_unterminated()
    {
        Assert.Null(SystemIntegration.ExtractExecutable(null));
        Assert.Null(SystemIntegration.ExtractExecutable("   "));
        Assert.Null(SystemIntegration.ExtractExecutable("\"C:\\no-end"));
    }

    [Fact]
    public void DriveScanner_finds_the_system_drive()
    {
        var drives = DriveScanner.Scan();
        Assert.NotEmpty(drives);
        string sysRoot = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.Contains(drives, d => string.Equals(d.Root, sysRoot, StringComparison.OrdinalIgnoreCase) || d.Root == "/");
    }
}
