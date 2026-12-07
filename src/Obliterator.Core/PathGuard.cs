namespace Obliterator.Core;

/// <summary>
/// Refuses targets whose destruction would break the OS or wipe a whole profile:
/// drive roots, system folders, the home directory itself, and their ancestors.
/// </summary>
public static class PathGuard
{
    private static readonly StringComparison Cmp =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Exact paths (and every ancestor of them) that must never be shredded.</summary>
    private static readonly Lazy<string[]> Exact = new(BuildExact);

    /// <summary>Trees that must never be touched at all, including their contents.</summary>
    private static readonly Lazy<string[]> Trees = new(BuildTrees);

    public static string Normalize(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (root is not null && full.Length > root.Length)
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full;
    }

    /// <summary>Returns a human readable reason if the path is protected, otherwise null.</summary>
    /// <remarks>
    /// The path is checked as given and again with symlinks / junctions in its parent folders resolved,
    /// so a protected folder can't be reached through a link (e.g. "C:\Documents and Settings" or a
    /// symlinked /home). The last component is not resolved: a link itself is only ever unlinked.
    /// </remarks>
    public static string? GetProtectionReason(string path)
    {
        string p = Normalize(path);
        if (Check(p) is { } reason) return reason;
        string resolved = ResolveParentLinks(p);
        return string.Equals(resolved, p, Cmp) ? null : Check(resolved);
    }

    private static string? Check(string p)
    {
        string? root = Path.GetPathRoot(p);
        if (root is not null && string.Equals(p.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), Cmp))
            return "Refusing to shred an entire drive or filesystem root.";

        foreach (var e in Exact.Value)
        {
            if (string.Equals(p, e, Cmp)) return $"\"{p}\" is a protected system or profile folder.";
            if (IsAncestor(p, e)) return $"\"{p}\" contains the protected folder \"{e}\".";
        }
        foreach (var t in Trees.Value)
        {
            if (string.Equals(p, t, Cmp) || IsAncestor(t, p) || IsAncestor(p, t))
                return $"\"{p}\" is inside the protected system folder \"{t}\".";
        }
        return null;
    }

    /// <summary>True if <paramref name="ancestor"/> strictly contains <paramref name="path"/>.</summary>
    public static bool IsAncestor(string ancestor, string path)
    {
        string a = ancestor.EndsWith(Path.DirectorySeparatorChar) ? ancestor : ancestor + Path.DirectorySeparatorChar;
        return path.Length > a.Length - 1 && path.StartsWith(a, Cmp) && !string.Equals(path, ancestor, Cmp);
    }

    /// <summary>
    /// Rewrites a normalized path so that none of the folders above its last component is a symlink or
    /// junction. Folders that don't exist or can't be inspected are kept as they are.
    /// </summary>
    private static string ResolveParentLinks(string fullPath)
    {
        string current = fullPath;
        for (int hop = 0; hop < 32; hop++) // bounds link cycles
        {
            string? root = Path.GetPathRoot(current);
            if (string.IsNullOrEmpty(root)) return current;
            string[] parts = current[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            string? rewritten = null;
            string prefix = root;
            for (int i = 0; i < parts.Length - 1 && rewritten is null; i++)
            {
                prefix = Path.Combine(prefix, parts[i]);
                string? target;
                try
                {
                    target = new DirectoryInfo(prefix).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                    target = target is not null && Path.IsPathFullyQualified(target) ? Normalize(target) : null;
                }
                catch { target = null; }
                if (target is null) continue;
                rewritten = target;
                for (int j = i + 1; j < parts.Length; j++) rewritten = Path.Combine(rewritten, parts[j]);
            }
            if (rewritten is null) return current;
            current = rewritten;
        }
        return current;
    }

    private static string[] BuildExact()
    {
        var list = new List<string?>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        list.Add(home);
        if (OperatingSystem.IsWindows())
        {
            list.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            list.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            list.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            list.Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            list.Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            list.Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
            list.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            string? users = Path.GetDirectoryName(home);
            list.Add(users);
            string? sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
            if (sysRoot is not null) list.Add(Path.Combine(sysRoot, "$Recycle.Bin"));
        }
        else
        {
            list.AddRange(["/home", "/root", "/var", "/opt", "/srv", "/mnt", "/media", "/tmp", "/run",
                Path.Combine(home, ".local"), Path.Combine(home, ".local", "share"), Path.Combine(home, ".config")]);
        }
        // Also protect the real location when a protected folder sits below a link (e.g. /home -> /var/home).
        return list.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => Normalize(s!))
            .SelectMany(s => new[] { s, ResolveParentLinks(s) }).Distinct().ToArray();
    }

    private static string[] BuildTrees()
    {
        if (OperatingSystem.IsWindows())
        {
            var list = new List<string?>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            };
            string? sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
            if (sysRoot is not null)
            {
                list.Add(Path.Combine(sysRoot, "System Volume Information"));
                list.Add(Path.Combine(sysRoot, "Recovery"));
                list.Add(Path.Combine(sysRoot, "Boot"));
            }
            return list.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => Normalize(s!)).ToArray();
        }
        return ["/bin", "/boot", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/libx32", "/proc", "/sbin", "/sys", "/usr", "/snap"];
    }
}
