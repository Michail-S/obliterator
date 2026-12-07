using System.Text;

namespace Obliterator.Core.Integration;

/// <summary>Escaping for the Exec= key of freedesktop.org desktop entries.</summary>
internal static class DesktopEntry
{
    /// <summary>
    /// Quotes one argument for an Exec= line. Inside double quotes, \ " ` and $ are escaped with a
    /// backslash; the value is then escaped again as a key-file string (\ becomes \\), and % is doubled so
    /// it isn't read as a field code. A literal backslash therefore ends up as four.
    /// </summary>
    public static string QuoteArgument(string s)
    {
        string quoted = "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$") + "\"";
        return quoted.Replace("\\", "\\\\").Replace("%", "%%");
    }

    /// <summary>
    /// Undoes the key-file string escaping and %% of an Exec= value, leaving the command line with its
    /// quoted-argument escapes (see <see cref="SystemIntegration.ExtractExecutable"/>).
    /// </summary>
    public static string UnescapeValue(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\\' && i + 1 < value.Length)
            {
                char next = value[++i];
                sb.Append(next switch { 's' => ' ', 'n' => '\n', 't' => '\t', 'r' => '\r', _ => next });
            }
            else if (c == '%' && i + 1 < value.Length && value[i + 1] == '%')
            {
                sb.Append('%');
                i++;
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
