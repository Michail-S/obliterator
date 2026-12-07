using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Obliterator.Core.Native;

[UnsupportedOSPlatform("windows")]
internal static partial class UnixNative
{
    public const int POSIX_FADV_DONTNEED = 4;

    [LibraryImport("libc", EntryPoint = "getuid")]
    public static partial uint GetUid();

    [LibraryImport("libc", EntryPoint = "posix_fadvise", SetLastError = true)]
    public static partial int PosixFadvise(int fd, long offset, long len, int advice);

    [LibraryImport("libc", EntryPoint = "sync")]
    public static partial void Sync();

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int Statx(int dirFd, string path, int flags, uint mask, byte* buffer);

    private const int AT_EMPTY_PATH = 0x1000;
    private const uint STATX_NLINK = 0x4;

    /// <summary>
    /// Number of hard links to an open file, or 1 if unknown. Uses statx (glibc 2.28+, Linux 4.11+), whose
    /// layout is the same on every architecture, unlike struct stat.
    /// </summary>
    public static unsafe uint GetLinkCount(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        try
        {
            byte* buffer = stackalloc byte[256]; // sizeof(struct statx)
            int fd = (int)handle.DangerousGetHandle();
            if (Statx(fd, "", AT_EMPTY_PATH, STATX_NLINK, buffer) != 0) return 1;
            if ((*(uint*)buffer & STATX_NLINK) == 0) return 1; // stx_mask: nlink not reported
            return *(uint*)(buffer + 16);                      // stx_nlink
        }
        catch { return 1; } // no statx in this libc
    }

    /// <summary>Drop the page cache for a file so the verification read comes from the device.</summary>
    public static void DropCache(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        try { PosixFadvise((int)handle.DangerousGetHandle(), 0, 0, POSIX_FADV_DONTNEED); }
        catch { /* best effort */ }
    }
}
