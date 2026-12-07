using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Obliterator.App.Services;

/// <summary>
/// One Obliterator process per user session. Later launches (e.g. one per item of an Explorer
/// multi-selection) forward their request over a named pipe and exit, so the user sees a single
/// confirmation for the whole selection and the trash autopilot never runs twice.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private static readonly string Id = BuildId();
    private static string MutexName => (OperatingSystem.IsWindows() ? @"Local\" : "") + "Obliterator-" + Id;
    private static string PipeName => "Obliterator-" + Id;

    private readonly Mutex? _mutex;
    private CancellationTokenSource? _cts;

    public bool IsPrimary { get; }

    private readonly object _handlerLock = new();
    private readonly List<IReadOnlyList<string>> _backlog = new();
    private Action<IReadOnlyList<string>>? _handler;

    // Message lines: "SHOW", "QUIT", "SHRED\t<path>" (confirm-and-shred window, from the context
    // menu) and "ADD\t<path>" (add to the main window's queue, for files dropped on the executable).
    private const string ShredPrefix = "SHRED\t";
    private const string AddPrefix = "ADD\t";

    /// <summary>
    /// Builds the message that hands <paramref name="fullPath"/> to the primary instance. The path
    /// is Base64-encoded: the protocol is line-based, and Linux file names may contain line breaks,
    /// which would otherwise split one path into several messages.
    /// </summary>
    public static string PathMessage(string fullPath, bool quickShred) =>
        (quickShred ? ShredPrefix : AddPrefix) + Convert.ToBase64String(Encoding.UTF8.GetBytes(fullPath));

    public static bool TryParsePathMessage(string line, out string path, out bool quickShred)
    {
        path = "";
        quickShred = line.StartsWith(ShredPrefix, StringComparison.Ordinal);
        string? encoded = quickShred ? line[ShredPrefix.Length..]
            : line.StartsWith(AddPrefix, StringComparison.Ordinal) ? line[AddPrefix.Length..]
            : null;
        if (encoded is null) return false;
        try { path = Encoding.UTF8.GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return false; }
        return path.Length > 0;
    }

    /// <summary>
    /// Sets the receiver. Messages arriving later are delivered on a thread-pool thread; messages
    /// that arrived before the UI was ready are buffered and delivered now, on the calling thread.
    /// </summary>
    public void SetHandler(Action<IReadOnlyList<string>> handler)
    {
        List<IReadOnlyList<string>> pending;
        lock (_handlerLock)
        {
            _handler = handler;
            pending = _backlog.ToList();
            _backlog.Clear();
        }
        foreach (var p in pending) handler(p);
    }

    private void Deliver(IReadOnlyList<string> lines)
    {
        Action<IReadOnlyList<string>>? h;
        lock (_handlerLock)
        {
            h = _handler;
            if (h is null) { _backlog.Add(lines); return; }
        }
        h(lines);
    }

    private SingleInstance(Mutex? mutex, bool primary)
    {
        _mutex = mutex;
        IsPrimary = primary;
    }

    private static string BuildId()
    {
        // Per-user name; hashed so the user name doesn't leak into a global object name.
        string user = Environment.UserDomainName + "\\" + Environment.UserName;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(user));
        return Convert.ToHexString(hash, 0, 8);
    }

    public static SingleInstance Acquire()
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: true, MutexName, out bool created);
            if (!created)
            {
                // The mutex may be abandoned by a crashed instance; try to take it over briefly.
                try { created = mutex.WaitOne(0); } catch (AbandonedMutexException) { created = true; }
            }
            return new SingleInstance(mutex, created);
        }
        catch
        {
            return new SingleInstance(null, true);
        }
    }

    public void StartServer()
    {
        if (!IsPrimary || _cts is not null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var lines = new List<string>();
                    while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                        if (line.Length > 0 && lines.Count < 100_000) lines.Add(line);
                    if (lines.Count > 0) Deliver(lines);
                }
                catch (OperationCanceledException) { break; }
                catch { await Task.Delay(100, CancellationToken.None).ConfigureAwait(false); }
            }
        }, ct);
    }

    /// <summary>Sends lines to the primary instance. Retries while it starts up.</summary>
    public static bool TrySend(IReadOnlyList<string> lines)
    {
        for (int attempt = 0; attempt < 25; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                client.Connect(400);
                using var writer = new StreamWriter(client, new UTF8Encoding(false));
                foreach (var l in lines) writer.WriteLine(l);
                writer.Flush();
                return true;
            }
            catch (TimeoutException) { }
            catch (IOException) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) { return false; }
        }
        return false;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        if (_mutex is not null)
        {
            if (IsPrimary) { try { _mutex.ReleaseMutex(); } catch { } }
            _mutex.Dispose();
        }
    }
}
