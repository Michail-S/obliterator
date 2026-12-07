using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Obliterator.Core.Native;

[SupportedOSPlatform("windows")]
internal static unsafe partial class WinNative
{
    public const int ERROR_HANDLE_EOF = 38;
    public const uint FSCTL_SET_COMPRESSION = 0x9C040;
    public const FileOptions FILE_FLAG_NO_BUFFERING = (FileOptions)0x20000000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WIN32_FIND_STREAM_DATA
    {
        public long StreamSize;
        public fixed char cStreamName[296];
    }

    // FILETIME is two DWORDs (4-byte aligned) — Pack=4 stops the ulongs from being padded to 8.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public ulong CreationTime;
        public ulong LastAccessTime;
        public ulong LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    // FILETIMEs are 4-byte aligned, as in BY_HANDLE_FILE_INFORMATION below.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    public struct WIN32_FIND_DATAW
    {
        public uint FileAttributes;
        public ulong CreationTime;   // FILETIME
        public ulong LastAccessTime; // FILETIME
        public ulong LastWriteTime;  // FILETIME
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint Reserved0;       // the reparse tag, when FILE_ATTRIBUTE_REPARSE_POINT is set
        public uint Reserved1;
        public fixed char FileName[260];
        public fixed char AlternateFileName[14];
    }

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindFirstFileExW(string fileName, int infoLevel, WIN32_FIND_DATAW* data, int searchOp, nint filter, int flags);

    /// <summary>The reparse tag of a file or folder, or null if it has none or can't be read.</summary>
    public static uint? GetReparseTag(string path)
    {
        WIN32_FIND_DATAW data;
        // FindExInfoBasic (1), FindExSearchNameMatch (0). Lists the entry itself, without opening it, so
        // it neither follows a link nor makes a cloud provider download a placeholder.
        nint h = FindFirstFileExW(ToExtendedPath(path), 1, &data, 0, 0, 0);
        if (h == -1) return null;
        FindClose(h);
        return (data.FileAttributes & 0x400) != 0 ? data.Reserved0 : null; // FILE_ATTRIBUTE_REPARSE_POINT
    }

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstStreamW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FindFirstStreamW(string fileName, int infoLevel, WIN32_FIND_STREAM_DATA* data, int flags);

    [LibraryImport("kernel32.dll", EntryPoint = "FindNextStreamW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindNextStreamW(nint handle, WIN32_FIND_STREAM_DATA* data);

    [LibraryImport("kernel32.dll", EntryPoint = "FindClose")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindClose(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetDiskFreeSpaceW(string rootPath, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetFileInformationByHandle(SafeFileHandle handle, BY_HANDLE_FILE_INFORMATION* info);

    [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(SafeFileHandle handle, uint code, void* inBuf, uint inSize, void* outBuf, uint outSize, out uint returned, nint overlapped);

    [LibraryImport("kernel32.dll", EntryPoint = "AttachConsole", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AttachConsole(int processId);

    [LibraryImport("shell32.dll", EntryPoint = "SHUpdateRecycleBinIcon")]
    public static partial void SHUpdateRecycleBinIcon();

    [LibraryImport("shell32.dll", EntryPoint = "SHChangeNotify")]
    public static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    public const int SHCNE_ASSOCCHANGED = 0x08000000;

    /// <summary>Enumerates named alternate data streams (excluding the unnamed main stream).</summary>
    public static List<(string Name, long Size)> GetAlternateStreams(string path)
    {
        var result = new List<(string, long)>();
        WIN32_FIND_STREAM_DATA data;
        nint h = FindFirstStreamW(ToExtendedPath(path), 0, &data, 0);
        if (h == -1) return result; // no streams / unsupported FS (FAT, exFAT, network)
        try
        {
            do
            {
                string name = new string(data.cStreamName); // e.g. ":Zone.Identifier:$DATA" or "::$DATA"
                if (name.EndsWith(":$DATA", StringComparison.OrdinalIgnoreCase))
                    name = name[..^":$DATA".Length];
                if (name.Length > 1) result.Add((name, data.StreamSize)); // skip "::$DATA" → ":" (main stream)
            } while (FindNextStreamW(h, &data));
        }
        finally { FindClose(h); }
        return result;
    }

    /// <summary>
    /// Adds the \\?\ prefix to a long, fully qualified path. .NET's own file APIs do this internally, but a
    /// direct Win32 call fails on paths of MAX_PATH characters or more unless long paths are enabled system-wide.
    /// </summary>
    private static string ToExtendedPath(string path)
    {
        if (path.Length < 260 || !Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    public static int GetClusterSize(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            // GetDiskFreeSpaceW needs a trailing backslash, which GetPathRoot omits for UNC shares.
            if (root is { Length: > 0 } && !root.EndsWith('\\')) root += '\\';
            if (root is not null && GetDiskFreeSpaceW(root, out uint spc, out uint bps, out _, out _))
            {
                long size = (long)spc * bps;
                if (size is > 0 and <= 2 * 1024 * 1024) return (int)size;
            }
        }
        catch { /* fall through */ }
        return 4096;
    }

    public static uint GetLinkCount(SafeFileHandle handle)
    {
        BY_HANDLE_FILE_INFORMATION info;
        return GetFileInformationByHandle(handle, &info) ? info.NumberOfLinks : 1;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
    private const int StorageDeviceSeekPenaltyProperty = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public int PropertyId;
        public int QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_SEEK_PENALTY_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        public byte IncursSeekPenalty;
    }

    /// <summary>
    /// True for spinning disks, false for SSD/flash, null when unknown. Opens the volume with no access
    /// rights, which is enough for this query and works without elevation.
    /// </summary>
    public static bool? GetSeekPenalty(string root)
    {
        string drive = (Path.GetPathRoot(root) ?? "").TrimEnd('\\');
        if (drive.Length != 2 || drive[1] != ':') return null;
        using var handle = CreateFileW(@"\\.\" + drive, 0, 3 /* share read|write */, 0, 3 /* OPEN_EXISTING */, 0, 0);
        if (handle.IsInvalid) return null;
        var query = new STORAGE_PROPERTY_QUERY { PropertyId = StorageDeviceSeekPenaltyProperty };
        DEVICE_SEEK_PENALTY_DESCRIPTOR result;
        if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, &query, (uint)sizeof(STORAGE_PROPERTY_QUERY),
                &result, (uint)sizeof(DEVICE_SEEK_PENALTY_DESCRIPTOR), out uint returned, 0) || returned < 9)
            return null;
        return result.IncursSeekPenalty != 0;
    }

    [LibraryImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, int* value, int size);

    /// <summary>Asks Windows 11 not to round this window's corners (DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_DONOTROUND).</summary>
    public static void SetSquareCorners(nint hwnd)
    {
        int preference = 1;
        try { DwmSetWindowAttribute(hwnd, 33, &preference, sizeof(int)); } catch { /* pre-Windows 11 corners are square anyway */ }
    }

    /// <summary>Turns off NTFS compression so the overwrite lands on real clusters instead of freshly compressed ones.</summary>
    public static bool Decompress(SafeFileHandle handle)
    {
        ushort format = 0; // COMPRESSION_FORMAT_NONE
        return DeviceIoControl(handle, FSCTL_SET_COMPRESSION, &format, sizeof(ushort), null, 0, out _, 0);
    }
}
