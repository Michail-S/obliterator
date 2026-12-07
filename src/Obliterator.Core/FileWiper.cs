using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using Obliterator.Core.Native;

namespace Obliterator.Core;

/// <summary>
/// Overwrites the content of a single file (and on NTFS its alternate data streams) in place,
/// then truncates, scrubs timestamps, obfuscates the name and deletes it.
///
/// Technique summary (after GNU shred, Eraser, BleachBit and SDelete):
///  * every pass is written through the cache and flushed to the device (FlushFileBuffers / fsync)
///    so passes cannot be coalesced in the page cache;
///  * the length is rounded up to the cluster size to also overwrite the slack after EOF;
///  * files small enough to be MFT-resident get an extra exact-length pass first;
///  * the last pass is verified with a cache-bypassing read;
///  * the name is replaced several times with random names of the same length, then a 1-char name.
/// </summary>
internal static class FileWiper
{
    public const int ChunkSize = 1536 * 1024; // divisible by 3 and 4096, so 3-byte patterns tile cleanly
    private const int ResidentThreshold = 1024;  // NTFS MFT record size
    private static readonly DateTime ScrubbedTimeUtc = OperatingSystem.IsWindows()
        ? DateTime.FromFileTimeUtc(10_000) // 1601-01-01 00:00:00.001, as Eraser does
        : DateTime.UnixEpoch;

    /// <summary>Bytes that will be written (and read back when verifying) for a stream of the given length; used for progress.</summary>
    public static long PlannedBytes(long length, int clusterSize, ShredOptions options)
    {
        if (length <= 0) return 0;
        long rounded = RoundUp(length, clusterSize);
        long total = rounded * WipeMethods.PassCountFor(options.Method, options.ZeroFinish);
        bool verify = options.Verify;
        if (length < ResidentThreshold) total += length;
        if (verify) total += rounded;
        return total;
    }

    public static long RoundUp(long value, int multiple) => value <= 0 ? 0 : (value + multiple - 1) / multiple * multiple;

    /// <summary>
    /// True for entries that point somewhere else: symlinks, junctions, mount points and other "name surrogate"
    /// reparse points such as WSL symlinks. They are removed without being followed. Other reparse points hold
    /// their own data (OneDrive and other cloud-sync files, deduplicated or compressed system files) and are
    /// shredded like ordinary files and folders.
    /// </summary>
    internal static bool IsLink(FileSystemInfo info)
    {
        if (info.LinkTarget is not null) return true;
        if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        if (!OperatingSystem.IsWindows()) return true;
        // If the tag can't be read, treat it as a link: removing a link never touches anything else.
        return WinNative.GetReparseTag(info.FullName) is not { } tag || (tag & 0x20000000) != 0; // IsReparseTagNameSurrogate
    }

    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    /// <summary>A cloud-sync placeholder whose contents are kept online only, so no data of it is on this disk.</summary>
    internal static bool IsOnlineOnly(FileInfo info) =>
        OperatingSystem.IsWindows() && (info.Attributes & (RecallOnDataAccess | FileAttributes.Offline)) != 0;

    /// <summary>
    /// Wipes one regular file and, when <see cref="ShredOptions.DeleteAfterWipe"/> is set, deletes it.
    /// Throws on failure; warnings are added to <paramref name="report"/>.
    /// </summary>
    public static void ShredFile(string path, ShredOptions options, int clusterSize, ShredReport report,
        Action<long> onBytes, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (IsLink(info))
        {
            // Remove the link only, never follow it.
            if (options.DeleteAfterWipe) info.Delete();
            Interlocked.Increment(ref report.FilesDeletedOnly);
            return;
        }
        if (IsOnlineOnly(info))
        {
            // Opening it would make the sync client download it first, and there's nothing on this disk to overwrite.
            if (options.DeleteAfterWipe) DeleteWithRetry(info.Delete, ct);
            report.Add(path, "Online-only file: its contents aren't stored on this PC, so it was deleted without overwriting.", IssueKind.Warning);
            Interlocked.Increment(ref report.FilesDeletedOnly);
            return;
        }

        var originalAttributes = info.Attributes;
        ClearReadOnly(info);

        bool wiped = false;
        try
        {
            wiped = WipeStream(path, info.Length, options, clusterSize, report, onBytes, ct, isAlternateStream: false);
            // Alternate data streams belong to the file, not to one of its names: when the main stream
            // was left alone because other hard links still use it, its streams are left alone too.
            if (wiped && OperatingSystem.IsWindows())
            {
                foreach (var (name, size) in WinNative.GetAlternateStreams(path))
                {
                    ct.ThrowIfCancellationRequested();
                    WipeStream(path + name, size, options, clusterSize, report, onBytes, ct, isAlternateStream: true);
                }
            }
        }
        catch
        {
            // Restore read-only so a failure doesn't silently change the file.
            TryRestoreAttributes(path, originalAttributes);
            throw;
        }

        if (!options.DeleteAfterWipe)
        {
            if (wiped) { Interlocked.Increment(ref report.FilesShredded); Interlocked.Add(ref report.BytesShredded, info.Length); }
            return;
        }

        // Timestamps are shared by every hard link, so they are only scrubbed when the content was wiped.
        string finalPath = ObfuscateName(path, options.RenamePasses, isDirectory: false, report, scrubTimes: wiped);
        DeleteWithRetry(() => File.Delete(finalPath), ct);

        if (wiped) { Interlocked.Increment(ref report.FilesShredded); Interlocked.Add(ref report.BytesShredded, info.Length); }
        else Interlocked.Increment(ref report.FilesDeletedOnly);
    }

    /// <summary>Overwrites one stream. Returns false if content was intentionally not wiped (e.g. hard links).</summary>
    private static bool WipeStream(string path, long length, ShredOptions options, int clusterSize, ShredReport report,
        Action<long> onBytes, CancellationToken ct, bool isAlternateStream)
    {
        using var fs = OpenWithRetry(path, ct);
        // The file may have grown since it was measured; cover its current size.
        length = Math.Max(length, fs.Length);

        if (!isAlternateStream)
        {
            uint links = OperatingSystem.IsWindows() ? WinNative.GetLinkCount(fs.SafeFileHandle) : UnixNative.GetLinkCount(fs.SafeFileHandle);
            if (links > 1)
            {
                report.Add(path, $"File has {links} hard links; other names still point at this data, so it was unlinked without overwriting.", IssueKind.Warning);
                onBytes(PlannedBytes(length, clusterSize, options));
                return false;
            }
        }

        if (OperatingSystem.IsWindows() && !isAlternateStream)
        {
            var attrs = File.GetAttributes(path);
            if (attrs.HasFlag(FileAttributes.Compressed))
            {
                report.Add(path, WinNative.Decompress(fs.SafeFileHandle)
                    ? "File was NTFS-compressed; it was decompressed first, but earlier compressed copies may survive in free space. Run a free-space wipe afterwards."
                    : "File is NTFS-compressed and couldn't be decompressed, so the overwrite may not reach the original clusters. Run a free-space wipe afterwards.",
                    IssueKind.Warning);
            }
            if (attrs.HasFlag(FileAttributes.Encrypted) || attrs.HasFlag(FileAttributes.SparseFile))
                report.Add(path, "File is EFS-encrypted or sparse; NTFS may relocate some clusters. Run a free-space wipe afterwards.", IssueKind.Warning);
        }

        if (length <= 0) { fs.SetLength(0); return true; }

        long rounded = RoundUp(length, clusterSize);
        int bufLen = (int)Math.Min(ChunkSize, rounded);
        byte[] bufA = GC.AllocateUninitializedArray<byte>(bufLen + 3, pinned: true);
        byte[] bufB = GC.AllocateUninitializedArray<byte>(bufLen + 3, pinned: true);

        var passes = WipeMethods.PassesFor(options.Method, options.ZeroFinish);

        // Small files may live inside the MFT record: overwrite exactly in place before the file grows.
        if (length < ResidentThreshold)
        {
            WritePass(fs, length, WipePass.Random(), bufA, bufB, null, onBytes, ct);
        }

        IncrementalHash? hash = null;
        for (int i = 0; i < passes.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            bool last = i == passes.Count - 1;
            if (last && options.Verify) hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            WritePass(fs, rounded, passes[i], bufA, bufB, hash, onBytes, ct);
        }

        if (hash is not null)
        {
            byte[] expected = hash.GetHashAndReset();
            hash.Dispose();
            byte[] actual = ReadBackHash(path, fs, rounded, onBytes, ct);
            if (!CryptographicOperations.FixedTimeEquals(expected, actual))
                throw new ShredException("Verification failed: the data read back from disk does not match what was written.");
        }

        if (!options.SkipTruncateForTests)
        {
            fs.SetLength(0);
            fs.Flush(flushToDisk: true);
        }
        return true;
    }

    private static void WritePass(FileStream fs, long len, WipePass pass, byte[] bufA, byte[] bufB,
        IncrementalHash? hash, Action<long> onBytes, CancellationToken ct)
    {
        int chunk = bufA.Length - 3;
        if (!pass.IsRandom)
        {
            byte[] pat = pass.Pattern!;
            for (int i = 0; i < bufA.Length; i++) bufA[i] = pat[i % pat.Length];
            for (long off = 0; off < len;)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(chunk, len - off);
                int phase = (int)(off % pat.Length);
                var span = bufA.AsSpan(phase, n);
                fs.Position = off;
                fs.Write(span);
                hash?.AppendData(span);
                off += n;
                onBytes(n);
            }
        }
        else
        {
            // Double buffering: the CSPRNG fills the next chunk while the current one is being written.
            byte[] cur = bufA, next = bufB;
            RandomNumberGenerator.Fill(cur.AsSpan(0, (int)Math.Min(chunk, len)));
            for (long off = 0; off < len;)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(chunk, len - off);
                long nextOff = off + n;
                Task? gen = null;
                if (nextOff < len)
                {
                    int nn = (int)Math.Min(chunk, len - nextOff);
                    byte[] target = next;
                    gen = Task.Run(() => RandomNumberGenerator.Fill(target.AsSpan(0, nn)));
                }
                fs.Position = off;
                fs.Write(cur, 0, n);
                hash?.AppendData(cur, 0, n);
                onBytes(n);
                gen?.Wait(ct);
                (cur, next) = (next, cur);
                off = nextOff;
            }
        }
        // Push this pass to the device before the next one starts, so passes are never merged in cache.
        fs.Flush(flushToDisk: true);
    }

    /// <summary>Reads the stream back without the OS cache and hashes it.</summary>
    private static unsafe byte[] ReadBackHash(string path, FileStream writer, long len, Action<long> onBytes, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        const int Align = 4096;
        int chunk = (int)Math.Min(ChunkSize, RoundUp(len, Align));
        void* mem = NativeMemory.AlignedAlloc((nuint)chunk, Align);
        try
        {
            var buffer = new Span<byte>(mem, chunk);
            if (OperatingSystem.IsWindows())
            {
                // FILE_FLAG_NO_BUFFERING: reads are served from the device, not the cache.
                using var reader = new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete,
                    Options = WinNative.FILE_FLAG_NO_BUFFERING, BufferSize = 0,
                });
                ReadAll(reader, buffer, len, hash, onBytes, ct, aligned: true);
            }
            else
            {
                UnixNative.DropCache(writer.SafeFileHandle);
                writer.Position = 0;
                ReadAll(writer, buffer, len, hash, onBytes, ct, aligned: false);
            }
        }
        finally { NativeMemory.AlignedFree(mem); }
        return hash.GetHashAndReset();
    }

    private static void ReadAll(FileStream s, Span<byte> buffer, long len, IncrementalHash hash, Action<long> onBytes, CancellationToken ct, bool aligned)
    {
        long off = 0;
        s.Position = 0;
        while (off < len)
        {
            ct.ThrowIfCancellationRequested();
            int want = (int)Math.Min(buffer.Length, len - off);
            int read = s.Read(buffer[..(aligned ? (int)RoundUp(want, 4096) : want)]);
            if (read <= 0) throw new ShredException("Verification failed: file ended early while reading back.");
            int use = Math.Min(read, want);
            hash.AppendData(buffer[..use]);
            off += use;
            onBytes(use);
        }
    }

    private static FileStream OpenWithRetry(string path, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.Open,
                    Access = FileAccess.ReadWrite,
                    Share = FileShare.Read, // our own verification reader needs read sharing
                    Options = FileOptions.WriteThrough,
                    BufferSize = 0,
                });
            }
            catch (IOException ex) when (IsSharingViolation(ex) && attempt < 5)
            {
                Task.Delay(200, ct).Wait(ct);
            }
            catch (IOException ex) when (IsSharingViolation(ex))
            {
                throw new ShredException("The file is open in another program. Close it and try again.", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new ShredException("Access denied. You may need to run as administrator or take ownership.", ex);
            }
        }
    }

    internal static bool IsSharingViolation(IOException ex) => OperatingSystem.IsWindows()
        ? ((ex.HResult & 0xFFFF) is 32 or 33) // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
        : (ex.HResult is 11 or 16 or 26);     // raw errno: EWOULDBLOCK (lock held by another FileStream), EBUSY, ETXTBSY

    internal static void ClearReadOnly(FileSystemInfo info)
    {
        try
        {
            if (info.Attributes.HasFlag(FileAttributes.ReadOnly))
                info.Attributes &= ~FileAttributes.ReadOnly;
            if (!OperatingSystem.IsWindows() && info is FileInfo fi)
            {
                var mode = fi.UnixFileMode;
                if (!mode.HasFlag(UnixFileMode.UserWrite) || !mode.HasFlag(UnixFileMode.UserRead))
                    fi.UnixFileMode = mode | UnixFileMode.UserWrite | UnixFileMode.UserRead;
            }
        }
        catch { /* the open will report a precise error */ }
    }

    private static void TryRestoreAttributes(string path, FileAttributes attrs)
    {
        try { if (File.Exists(path)) File.SetAttributes(path, attrs); } catch { }
    }

    private const string NameChars = "abcdefghijklmnopqrstuvwxyz0123456789";
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "con", "prn", "aux", "nul", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
      "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9" };

    internal static string RandomName(int length)
    {
        while (true)
        {
            string s = RandomNumberGenerator.GetString(NameChars, Math.Clamp(length, 1, 200));
            if (!Reserved.Contains(s)) return s;
        }
    }

    /// <summary>
    /// Scrubs timestamps (unless <paramref name="scrubTimes"/> is false) and renames the entry several times;
    /// returns its final path.
    /// </summary>
    internal static string ObfuscateName(string path, int passes, bool isDirectory, ShredReport report, bool scrubTimes = true)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir is null) return path;
        string current = path;
        int len = Math.Max(1, Path.GetFileName(path).Length);

        try
        {
            if (scrubTimes) ScrubTimes(current, isDirectory);
            for (int i = 0; i < passes; i++)
                current = RenameTo(current, dir, len, isDirectory);
            if (len > 1) current = RenameTo(current, dir, 1, isDirectory);
            if (scrubTimes) ScrubTimes(current, isDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Add(path, "The name could not be scrubbed before deletion: " + ex.Message, IssueKind.Warning);
        }
        return current;
    }

    private static string RenameTo(string current, string dir, int len, bool isDirectory)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            // After repeated collisions use a longer name, in case every short name is already taken.
            string candidate = Path.Combine(dir, RandomName(len + attempt / 10));
            if (File.Exists(candidate) || Directory.Exists(candidate)) continue;
            try
            {
                if (isDirectory) Directory.Move(current, candidate);
                else File.Move(current, candidate);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate)) { }
        }
        return current;
    }

    private static void ScrubTimes(string path, bool isDirectory)
    {
        try
        {
            if (isDirectory)
            {
                if (OperatingSystem.IsWindows()) Directory.SetCreationTimeUtc(path, ScrubbedTimeUtc);
                Directory.SetLastWriteTimeUtc(path, ScrubbedTimeUtc);
                Directory.SetLastAccessTimeUtc(path, ScrubbedTimeUtc);
            }
            else
            {
                if (OperatingSystem.IsWindows()) File.SetCreationTimeUtc(path, ScrubbedTimeUtc);
                File.SetLastWriteTimeUtc(path, ScrubbedTimeUtc);
                File.SetLastAccessTimeUtc(path, ScrubbedTimeUtc);
            }
        }
        catch { /* timestamps are best effort */ }
    }

    internal static void DeleteWithRetry(Action delete, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { delete(); return; }
            catch (IOException ex) when (IsSharingViolation(ex) && attempt < 5)
            {
                // Antivirus / indexers often hold a file for a moment after it is modified.
                Task.Delay(150 * (attempt + 1), ct).Wait(ct);
            }
            catch (UnauthorizedAccessException) when (attempt < 2)
            {
                Task.Delay(100, ct).Wait(ct);
            }
        }
    }
}
