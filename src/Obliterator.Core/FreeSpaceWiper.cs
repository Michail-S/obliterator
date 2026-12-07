using System.Diagnostics;
using System.Security.Cryptography;

namespace Obliterator.Core;

public readonly record struct FreeSpaceProgress(long BytesDone, long BytesTotal, string Phase, double BytesPerSecond)
{
    public double Fraction => BytesTotal <= 0 ? 0 : Math.Clamp((double)BytesDone / BytesTotal, 0, 1);
}

/// <summary>
/// Overwrites a volume's free space by filling it through the file system (never raw sectors,
/// which would race with the OS allocator — SDelete's reasoning), then fills free MFT / inode
/// records with tiny files so remnants of small, resident files are overwritten too.
/// </summary>
public static class FreeSpaceWiper
{
    private const long MaxFileSize = 4L * 1024 * 1024 * 1024 - 64 * 1024; // FAT32-safe
    private const int Chunk = 4 * 1024 * 1024;
    private const int MaxSmallFiles = 200_000;

    public static async Task<(long BytesWritten, TimeSpan Elapsed, bool Cancelled)> WipeAsync(
        string directoryOnVolume, IProgress<FreeSpaceProgress>? progress, CancellationToken ct)
    {
        return await Task.Run(() => Wipe(directoryOnVolume, progress, ct), CancellationToken.None).ConfigureAwait(false);
    }

    private static (long, TimeSpan, bool) Wipe(string dirOnVolume, IProgress<FreeSpaceProgress>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string work = Path.Combine(dirOnVolume, ".obliterator-free-" + FileWiper.RandomName(8));
        Directory.CreateDirectory(work);
        // Created now, while there is room: on a full volume (ext4 in particular) a new folder can't be made.
        string small = Path.Combine(work, "m");
        Directory.CreateDirectory(small);
        string fullDir = Path.GetFullPath(dirOnVolume);
        // On Linux every path has the root "/"; DriveInfo accepts any folder there and reports the volume it is on.
        var drive = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(fullDir)! : fullDir);
        long total = Math.Max(1, drive.AvailableFreeSpace);
        long written = 0;
        bool cancelled = false;
        byte[] buf = GC.AllocateUninitializedArray<byte>(Chunk, pinned: true);
        byte[] next = GC.AllocateUninitializedArray<byte>(Chunk, pinned: true);
        long lastReport = 0;

        void Report(string phase)
        {
            if (sw.ElapsedMilliseconds - lastReport < 100) return;
            lastReport = sw.ElapsedMilliseconds;
            progress?.Report(new FreeSpaceProgress(written, total, phase, written / Math.Max(0.001, sw.Elapsed.TotalSeconds)));
        }

        try
        {
            // Phase 1: big files of random data until the disk is full. Random (not zeros) so
            // transparent compression can't shrink the fill and leave clusters untouched.
            RandomNumberGenerator.Fill(buf);
            bool full = false;
            int index = 0;
            while (!full)
            {
                ct.ThrowIfCancellationRequested();
                string file = Path.Combine(work, $"f{index++:D5}");
                FileStream fs;
                try { fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0, FileOptions.WriteThrough); }
                catch (IOException) { break; } // can't even create a file: the volume is full
                using var _ = fs;
                long fileBytes = 0;
                int size = Chunk;
                while (fileBytes < MaxFileSize)
                {
                    ct.ThrowIfCancellationRequested();
                    var gen = Task.Run(() => RandomNumberGenerator.Fill(next));
                    // Stop exactly at MaxFileSize: a full chunk past it would exceed FAT32's 4 GiB - 1 limit.
                    int n = (int)Math.Min(size, MaxFileSize - fileBytes);
                    try
                    {
                        fs.Write(buf, 0, n);
                        fileBytes += n; written += n;
                    }
                    catch (IOException) when (size > 512)
                    {
                        size /= 2; // close to full: shrink the write to use the last clusters
                        gen.Wait(ct);
                        continue;
                    }
                    catch (IOException)
                    {
                        full = true;
                        gen.Wait(ct);
                        break;
                    }
                    gen.Wait(ct);
                    (buf, next) = (next, buf);
                    Report("Overwriting free space");
                }
                try { fs.Flush(true); } catch (IOException) { full = true; }
            }

            // Phase 2: tiny files to occupy (and so overwrite) free MFT records / inode slack.
            ct.ThrowIfCancellationRequested();
            byte[] tiny = new byte[700];
            for (int i = 0; i < MaxSmallFiles; i++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    RandomNumberGenerator.Fill(tiny);
                    File.WriteAllBytes(Path.Combine(small, i.ToString("x")), tiny);
                }
                catch (IOException) { break; }
                if (i % 500 == 0) Report("Overwriting free file-table records");
            }
        }
        catch (OperationCanceledException) { cancelled = true; }
        finally
        {
            progress?.Report(new FreeSpaceProgress(written, total, "Cleaning up", 0));
            try { Directory.Delete(work, recursive: true); } catch { /* retried below */ }
            if (Directory.Exists(work))
            {
                Thread.Sleep(500);
                try { Directory.Delete(work, recursive: true); } catch { }
            }
        }
        return (written, sw.Elapsed, cancelled);
    }
}
