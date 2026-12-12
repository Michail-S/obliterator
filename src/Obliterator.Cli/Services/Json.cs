using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Obliterator.Core;

namespace Obliterator.Cli.Services;

/// <summary>Machine-readable output (--json), written with Utf8JsonWriter so it needs no reflection and trims cleanly.</summary>
internal static class Json
{
    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        // Keeps non-ASCII paths readable; control characters are still escaped.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Write(TextWriter output, Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, Options)) write(writer);
        output.Write(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
        output.WriteLine();
        output.Flush();
    }

    public static void Date(this Utf8JsonWriter w, string name, DateTime? utc)
    {
        if (utc is { } value) w.WriteString(name, DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
        else w.WriteNull(name);
    }

    public static void Report(Utf8JsonWriter w, ShredReport report, string? method)
    {
        w.WriteStartObject();
        if (method is not null) w.WriteString("method", method);
        w.WriteBoolean("success", report.Success);
        w.WriteBoolean("cancelled", report.Cancelled);
        w.WriteNumber("filesShredded", report.FilesShredded);
        w.WriteNumber("filesDeletedOnly", report.FilesDeletedOnly);
        w.WriteNumber("foldersRemoved", report.DirectoriesRemoved);
        w.WriteNumber("bytesShredded", report.BytesShredded);
        w.WriteNumber("seconds", Math.Round(report.Elapsed.TotalSeconds, 3));
        w.WriteStartArray("issues");
        foreach (var issue in report.Issues)
        {
            w.WriteStartObject();
            w.WriteString("path", issue.Path);
            w.WriteString("kind", issue.Kind == IssueKind.Error ? "error" : "warning");
            w.WriteString("message", issue.Message);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
