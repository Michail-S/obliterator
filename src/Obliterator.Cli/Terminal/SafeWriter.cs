using System.Text;

namespace Obliterator.Cli.Terminal;

/// <summary>
/// A buffered UTF-8 writer that goes quiet instead of throwing once its stream is gone: a closed pipe
/// ("obliterator-cli trash list | head") or a terminal that hung up mid-operation must not crash a
/// shred or skip its clean-up.
/// </summary>
internal sealed class SafeWriter(Stream stream) : TextWriter
{
    private readonly StreamWriter _inner = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 16 * 1024) { AutoFlush = false };
    private readonly Lock _lock = new();

    /// <summary>True once a write failed; nothing more is written.</summary>
    public bool Broken { get; private set; }

    public override Encoding Encoding => _inner.Encoding;

    public override void Write(char value) => Guard(() => _inner.Write(value));
    public override void Write(string? value) => Guard(() => _inner.Write(value));
    public override void Write(char[] buffer, int index, int count) => Guard(() => _inner.Write(buffer, index, count));
    public override void WriteLine(string? value) => Guard(() => { _inner.Write(value); _inner.Write(CoreNewLine); });
    public override void Flush() => Guard(_inner.Flush);

    private void Guard(Action write)
    {
        lock (_lock)
        {
            if (Broken) return;
            try { write(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or NotSupportedException)
            {
                Broken = true;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Guard(_inner.Flush);
        base.Dispose(disposing);
    }
}
