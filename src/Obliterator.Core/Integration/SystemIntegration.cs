namespace Obliterator.Core.Integration;

/// <summary>Explorer / file-manager context menus, start-at-login and per-user installation.</summary>
public abstract class SystemIntegration
{
    public static SystemIntegration ForCurrentPlatform() =>
        OperatingSystem.IsWindows() ? new WindowsIntegration() : new LinuxIntegration();

    public const string ShredVerb = "Shred permanently";

    /// <summary>Path of the running executable.</summary>
    public static string CurrentExecutable =>
        Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine executable path.");

    /// <summary>Where Install() puts the app.</summary>
    public abstract string InstallPath { get; }

    public bool IsRunningFromInstallLocation => SamePath(CurrentExecutable, InstallPath);

    public bool IsInstalled => File.Exists(InstallPath);

    /// <summary>Version recorded by the last <see cref="Install"/>, or null if unknown (not installed, or installed by an older build).</summary>
    public abstract string? InstalledVersion();

    /// <summary>True when both paths name the same file (case-insensitive on Windows).</summary>
    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Human readable names of the shells this integration covers.</summary>
    public abstract string ContextMenuTargets { get; }

    public abstract bool IsContextMenuEnabled();
    public abstract void SetContextMenu(bool enabled, string exePath);

    public abstract bool IsStartAtLoginEnabled();
    public abstract void SetStartAtLogin(bool enabled, string exePath);

    /// <summary>The raw command line of the registered context-menu / autostart entry, if any.</summary>
    protected abstract string? RegisteredContextMenuCommand();
    protected abstract string? RegisteredStartAtLoginCommand();

    /// <summary>
    /// Re-points enabled entries whose executable no longer exists (the app was moved or the old copy
    /// deleted), so right-click and autostart keep working. Entries pointing at another copy that still
    /// exists are left alone. Returns the names of the entries that were repaired.
    /// </summary>
    public IReadOnlyList<string> RepairMovedTargets(string exePath)
    {
        var repaired = new List<string>();
        if (IsContextMenuEnabled() && IsStale(RegisteredContextMenuCommand()))
        {
            SetContextMenu(true, exePath);
            repaired.Add("context menu");
        }
        if (IsStartAtLoginEnabled() && IsStale(RegisteredStartAtLoginCommand()))
        {
            SetStartAtLogin(true, exePath);
            repaired.Add("start at login");
        }
        return repaired;
    }

    private static bool IsStale(string? command) =>
        ExtractExecutable(command, backslashEscapes: !OperatingSystem.IsWindows()) is { } exe && !File.Exists(exe);

    /// <summary>
    /// The program path at the start of a command line: <c>"C:\x\app.exe" --shred "%1"</c>,
    /// a shell-quoted <c>exec '/opt/app' …</c>, or a desktop-entry <c>"/opt/app" …</c>.
    /// </summary>
    internal static string? ExtractExecutable(string? command, bool backslashEscapes = false)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.Trim();
        if (command.StartsWith("exec ", StringComparison.Ordinal)) command = command[5..].TrimStart();
        if (command.Length == 0) return null;
        char quote = command[0];
        if (quote is '"' or '\'')
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 1; i < command.Length; i++)
            {
                char c = command[i];
                if (backslashEscapes && quote == '"' && c == '\\' && i + 1 < command.Length) { sb.Append(command[++i]); continue; }
                if (c == quote) return sb.ToString();
                sb.Append(c);
            }
            return null;
        }
        int space = command.IndexOf(' ');
        return space < 0 ? command : command[..space];
    }

    /// <summary>
    /// Copies the running executable to <see cref="InstallPath"/> and registers it as an installed app
    /// (launcher entry, and on Windows the Apps list) under <paramref name="version"/>. Safe to repeat for updates.
    /// </summary>
    public abstract void Install(byte[]? iconPng, string version);

    /// <summary>Removes menus, autostart, launcher entry and the installed binary (when not running from it).</summary>
    public abstract void Uninstall();

    protected static void CopyExecutable(string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string src = CurrentExecutable;
        if (SamePath(src, target)) return;
        string tmp = target + ".new";
        File.Copy(src, tmp, overwrite: true);
        try { File.Move(tmp, target, overwrite: true); }
        catch (IOException) when (OperatingSystem.IsWindows() && File.Exists(target))
        {
            // The installed copy is running (e.g. background agent): move it aside, Windows allows renaming a running exe.
            string old = target + ".old";
            try { File.Delete(old); } catch { }
            File.Move(target, old);
            File.Move(tmp, target);
        }
    }
}
