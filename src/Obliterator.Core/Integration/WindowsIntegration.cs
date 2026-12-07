using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Obliterator.Core.Native;

namespace Obliterator.Core.Integration;

/// <summary>
/// Classic per-user Explorer verbs (HKCU, no admin rights). On Windows 11 these appear under
/// "Show more options" / Shift+F10; a top-level Windows 11 entry requires a signed sparse package.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsIntegration : SystemIntegration
{
    private const string VerbKey = "Obliterator.Shred";
    private static readonly string[] ShellRoots =
    [
        @"Software\Classes\*\shell\" + VerbKey,
        @"Software\Classes\Directory\shell\" + VerbKey,
    ];
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Obliterator";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Obliterator";
    // Lets Win+R, the address bar and "start obliterator" find the app by name without it being on PATH.
    private const string AppPathsKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths\Obliterator.exe";

    public override string InstallPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Obliterator", "Obliterator.exe");

    private static string StartMenuShortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Obliterator.lnk");

    public override string ContextMenuTargets => "File Explorer";

    public override bool IsContextMenuEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ShellRoots[0] + @"\command");
        return key?.GetValue(null) is string s && s.Contains("--shred", StringComparison.OrdinalIgnoreCase);
    }

    public override void SetContextMenu(bool enabled, string exePath)
    {
        foreach (var root in ShellRoots)
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
            if (!enabled) continue;
            using var verb = Registry.CurrentUser.CreateSubKey(root);
            verb.SetValue("MUIVerb", ShredVerb);
            verb.SetValue("Icon", $"\"{exePath}\",0");
            verb.SetValue("MultiSelectModel", "Player"); // allow any number of selected items
            verb.SetValue("Position", "Bottom");
            using var cmd = verb.CreateSubKey("command");
            cmd.SetValue(null, $"\"{exePath}\" --shred \"%1\"");
        }
        WinNative.SHChangeNotify(WinNative.SHCNE_ASSOCCHANGED, 0, 0, 0);
    }

    protected override string? RegisteredContextMenuCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ShellRoots[0] + @"\command");
        return key?.GetValue(null) as string;
    }

    protected override string? RegisteredStartAtLoginCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) as string;
    }

    public override bool IsStartAtLoginEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunValue) is string;
    }

    public override void SetStartAtLogin(bool enabled, string exePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(RunValue, $"\"{exePath}\" --background");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    public override string? InstalledVersion()
    {
        if (!IsInstalled) return null;
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        return key?.GetValue("DisplayVersion") as string;
    }

    public override void Install(byte[]? iconPng, string version)
    {
        CopyExecutable(InstallPath);
        string dir = Path.GetDirectoryName(InstallPath)!;
        TryCreateShortcut(StartMenuShortcut, InstallPath, "Securely shred files and empty the Recycle Bin");

        // The entry in Settings › Apps (and the classic Programs and Features).
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "Obliterator");
            key.SetValue("DisplayVersion", version);
            key.SetValue("Publisher", "Obliterator");
            key.SetValue("Comments", "Securely shred files and empty the Recycle Bin");
            key.SetValue("DisplayIcon", $"\"{InstallPath}\",0");
            key.SetValue("InstallLocation", dir);
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            key.SetValue("UninstallString", $"\"{InstallPath}\" --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            try { key.SetValue("EstimatedSize", (int)(new FileInfo(InstallPath).Length / 1024), RegistryValueKind.DWord); } catch { }
        }

        using (var appPath = Registry.CurrentUser.CreateSubKey(AppPathsKey))
        {
            appPath.SetValue(null, InstallPath);
            appPath.SetValue("Path", dir);
        }
    }

    public override void Uninstall()
    {
        SetContextMenu(false, "");
        SetStartAtLogin(false, "");
        try { File.Delete(StartMenuShortcut); } catch { }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(AppPathsKey, throwOnMissingSubKey: false);
        if (!IsRunningFromInstallLocation)
        {
            try { File.Delete(InstallPath); } catch { }
        }
        else
        {
            // A running exe can't delete itself: let cmd remove the folder once we've exited.
            string dir = Path.GetDirectoryName(InstallPath)!;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{dir}\"",
                CreateNoWindow = true, UseShellExecute = false,
            });
        }
    }

    // ---- Start-menu shortcut via IShellLinkW (source-generated COM, trim-safe) ----

    private static void TryCreateShortcut(string lnkPath, string target, string description)
    {
        try
        {
            Guid clsid = new("00021401-0000-0000-C000-000000000046");
            Guid iid = typeof(IShellLinkW).GUID;
            int hr = CoCreateInstance(clsid, 0, 1 /* CLSCTX_INPROC_SERVER */, iid, out nint ptr);
            if (hr < 0) return;
            var cw = new StrategyBasedComWrappers();
            var link = (IShellLinkW)cw.GetOrCreateObjectForComInstance(ptr, CreateObjectFlags.None);
            Marshal.Release(ptr);
            link.SetPath(target);
            link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
            link.SetDescription(description);
            link.SetIconLocation(target, 0);
            Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);
            ((IPersistFile)link).Save(lnkPath, true);
        }
        catch { /* shortcut is a convenience */ }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint ppv);

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal partial interface IShellLinkW
    {
        void GetPath(nint pszFile, int cch, nint pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription(nint pszName, int cch);
        void SetDescription(string pszName);
        void GetWorkingDirectory(nint pszDir, int cch);
        void SetWorkingDirectory(string pszDir);
        void GetArguments(nint pszArgs, int cch);
        void SetArguments(string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation(nint pszIconPath, int cch, out int piIcon);
        void SetIconLocation(string pszIconPath, int iIcon);
        void SetRelativePath(string pszPathRel, uint dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath(string pszFile);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010c-0000-0000-C000-000000000046")]
    internal partial interface IPersist
    {
        void GetClassID(out Guid pClassID);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile : IPersist
    {
        [PreserveSig] int IsDirty();
        void Load(string pszFileName, uint dwMode);
        void Save(string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted(string pszFileName);
        void GetCurFile(out nint ppszFileName);
    }
}
