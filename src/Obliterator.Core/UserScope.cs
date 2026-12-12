using System.Security.Cryptography;
using System.Text;

namespace Obliterator.Core;

/// <summary>
/// Names of the per-user objects that Obliterator processes use to find each other: the desktop app's
/// single-instance mutex and pipe. Shared by the desktop app and the command line, so they must never change
/// between versions: an older installed copy and a newer one have to recognise each other.
/// </summary>
public static class UserScope
{
    /// <summary>Hashed so the user name doesn't leak into a global object name.</summary>
    public static string Id { get; } = BuildId();

    /// <summary>Held by the desktop app for as long as it runs (window or tray).</summary>
    public static string DesktopMutexName => (OperatingSystem.IsWindows() ? @"Local\" : "") + "Obliterator-" + Id;

    public static string DesktopPipeName => "Obliterator-" + Id;

    private static string BuildId()
    {
        string user = Environment.UserDomainName + "\\" + Environment.UserName;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(user));
        return Convert.ToHexString(hash, 0, 8);
    }

    /// <summary>
    /// True while the desktop app runs for this user. On Windows the mutex exists exactly as long as a process
    /// has it open, so opening is enough, and the probe never creates it (an app starting at that instant could
    /// mistake the probe for a running copy). On Linux a mutex left by a crashed app can still be opened, so the
    /// probe takes it for an instant instead.
    /// </summary>
    public static bool IsDesktopAppRunning()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!Mutex.TryOpenExisting(DesktopMutexName, out var existing)) return false;
                existing.Dispose();
                return true;
            }
            using var mutex = new Mutex(initiallyOwned: false, DesktopMutexName, out _);
            bool acquired;
            try { acquired = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; } // its owner died: not running
            if (!acquired) return true;
            mutex.ReleaseMutex();
            return false;
        }
        catch (UnauthorizedAccessException) { return true; } // exists, created by an elevated copy
        catch { return false; }
    }
}
