using System.Xml.Linq;

namespace Obliterator.Core.Integration;

/// <summary>
/// Context menus for Nautilus/GNOME Files (scripts), Dolphin/KDE (service menu), Nemo/Cinnamon (action)
/// and Thunar/XFCE (custom action); autostart via XDG autostart; install into ~/.local.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class LinuxIntegration : SystemIntegration
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string DataHome => Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Path.Combine(Home, ".local", "share");
    private static string ConfigHome => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : Path.Combine(Home, ".config");

    public override string InstallPath => Path.Combine(Home, ".local", "bin", "obliterator");

    private static string NautilusScript => Path.Combine(DataHome, "nautilus", "scripts", ShredVerb);
    private static string DolphinMenu => Path.Combine(DataHome, "kio", "servicemenus", "obliterator.desktop");
    private static string DolphinMenuKf5 => Path.Combine(DataHome, "kservices5", "ServiceMenus", "obliterator.desktop");
    private static string NemoAction => Path.Combine(DataHome, "nemo", "actions", "obliterator.nemo_action");
    private static string ThunarUca => Path.Combine(ConfigHome, "Thunar", "uca.xml");
    private static string AutostartFile => Path.Combine(ConfigHome, "autostart", "obliterator.desktop");
    private static string LauncherFile => Path.Combine(DataHome, "applications", "obliterator.desktop");
    private static string IconFile => Path.Combine(DataHome, "icons", "hicolor", "256x256", "apps", "obliterator.png");
    private const string ThunarId = "obliterator-shred-0001";

    public override string ContextMenuTargets => "Files (Nautilus), Dolphin, Nemo and Thunar";

    public override bool IsContextMenuEnabled() =>
        File.Exists(NautilusScript) || File.Exists(DolphinMenu) || File.Exists(NemoAction);

    private static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";
    private static string DesktopExec(string s) => DesktopEntry.QuoteArgument(s);

    public override void SetContextMenu(bool enabled, string exePath)
    {
        if (!enabled)
        {
            foreach (var f in new[] { NautilusScript, DolphinMenu, DolphinMenuKf5, NemoAction }) TryDelete(f);
            EditThunar(null);
            return;
        }

        // Nautilus passes the selection as arguments (and in NAUTILUS_SCRIPT_SELECTED_FILE_PATHS).
        WriteExecutable(NautilusScript, $"#!/bin/sh\nexec {Quote(exePath)} --shred \"$@\"\n");

        string service = $"""
            [Desktop Entry]
            Type=Service
            MimeType=all/all;
            X-KDE-ServiceTypes=KonqPopupMenu/Plugin
            Actions=obliteratorShred;
            X-KDE-Priority=TopLevel

            [Desktop Action obliteratorShred]
            Name={ShredVerb}
            Icon=edit-delete-shred
            Exec={DesktopExec(exePath)} --shred %F
            """;
        WriteExecutable(DolphinMenu, service + "\n");
        WriteExecutable(DolphinMenuKf5, service + "\n");

        WriteFile(NemoAction, $"""
            [Nemo Action]
            Name={ShredVerb}
            Comment=Overwrite and delete the selected items
            Exec={DesktopExec(exePath)} --shred %F
            Icon-Name=edit-delete-shred
            Selection=notnone
            Extensions=any;
            Quote=double
            """ + "\n");

        EditThunar(exePath);
    }

    private static void EditThunar(string? exePath)
    {
        try
        {
            if (!File.Exists(ThunarUca) && exePath is null) return;
            XDocument doc = File.Exists(ThunarUca) ? XDocument.Load(ThunarUca) : new XDocument(new XElement("actions"));
            var root = doc.Root ?? new XElement("actions");
            root.Elements("action").Where(a => (string?)a.Element("unique-id") == ThunarId).Remove();
            if (exePath is not null)
            {
                root.Add(new XElement("action",
                    new XElement("icon", "edit-delete-shred"),
                    new XElement("name", ShredVerb),
                    new XElement("submenu", ""),
                    new XElement("unique-id", ThunarId),
                    new XElement("command", $"{Quote(exePath)} --shred %F"),
                    new XElement("description", "Overwrite and delete the selected items"),
                    new XElement("range", "*"),
                    new XElement("patterns", "*"),
                    new XElement("directories"), new XElement("audio-files"), new XElement("image-files"),
                    new XElement("other-files"), new XElement("text-files"), new XElement("video-files")));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(ThunarUca)!);
            string tmp = ThunarUca + ".obliterator-tmp";
            // No byte-order mark: Thunar reads the file with GLib's XML parser, which doesn't expect one.
            var settings = new System.Xml.XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), Indent = true };
            using (var writer = System.Xml.XmlWriter.Create(tmp, settings)) doc.Save(writer);
            File.Move(tmp, ThunarUca, overwrite: true);
        }
        catch { /* malformed uca.xml: leave the user's file untouched */ }
    }

    protected override string? RegisteredContextMenuCommand()
    {
        // The Nautilus script holds "exec '<exe>' --shred"; fall back to the Dolphin/Nemo Exec= line.
        if (File.Exists(NautilusScript))
            return File.ReadLines(NautilusScript).FirstOrDefault(l => l.StartsWith("exec ", StringComparison.Ordinal));
        foreach (var f in new[] { DolphinMenu, NemoAction })
            if (ExecLine(f) is { } exec) return exec;
        return null;
    }

    protected override string? RegisteredStartAtLoginCommand() => ExecLine(AutostartFile);

    private static string? ExecLine(string file) =>
        File.Exists(file) && File.ReadLines(file).FirstOrDefault(l => l.StartsWith("Exec=", StringComparison.Ordinal)) is { } line
            ? DesktopEntry.UnescapeValue(line["Exec=".Length..])
            : null;

    public override bool IsStartAtLoginEnabled() => File.Exists(AutostartFile);

    public override void SetStartAtLogin(bool enabled, string exePath)
    {
        if (!enabled) { TryDelete(AutostartFile); return; }
        WriteFile(AutostartFile, $"""
            [Desktop Entry]
            Type=Application
            Name=Obliterator
            Comment=Trash autopilot for Obliterator
            Exec={DesktopExec(exePath)} --background
            Icon=obliterator
            Terminal=false
            X-GNOME-Autostart-enabled=true
            NoDisplay=true
            """ + "\n");
    }

    private const string VersionKey = "X-Obliterator-Version=";

    /// <summary>Read back from the launcher entry; the desktop-entry spec's own Version key is the spec version, not ours.</summary>
    public override string? InstalledVersion() =>
        IsInstalled && File.Exists(LauncherFile) &&
        File.ReadLines(LauncherFile).FirstOrDefault(l => l.StartsWith(VersionKey, StringComparison.Ordinal)) is { } line
            ? line[VersionKey.Length..].Trim()
            : null;

    public override void Install(byte[]? iconPng, string version)
    {
        CopyExecutable(InstallPath);
        File.SetUnixFileMode(InstallPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                          UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        if (iconPng is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IconFile)!);
            File.WriteAllBytes(IconFile, iconPng);
        }
        WriteFile(LauncherFile, $"""
            [Desktop Entry]
            Type=Application
            Name=Obliterator
            GenericName=File Shredder
            Comment=Securely shred files and empty the trash
            Exec={DesktopExec(InstallPath)} %F
            Icon={(iconPng is not null ? IconFile : "edit-delete-shred")}
            Terminal=false
            Categories=System;Security;
            Keywords=shred;wipe;erase;delete;secure;trash;
            StartupWMClass=Obliterator
            {VersionKey}{version}
            """ + "\n");
    }

    public override void Uninstall()
    {
        SetContextMenu(false, "");
        SetStartAtLogin(false, "");
        TryDelete(LauncherFile);
        TryDelete(IconFile);
        TryDelete(InstallPath); // unlinking a running binary is fine on Linux
    }

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.Replace("\r\n", "\n"));
    }

    private static void WriteExecutable(string path, string content)
    {
        WriteFile(path, content);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                   UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
}
