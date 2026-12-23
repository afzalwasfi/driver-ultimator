using System.Text;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>Parses the KEY=value format of /etc/os-release (see os-release(5)).</summary>
internal static class OsReleaseParser
{
    /// <summary>Returns the keys and unquoted values. Comments and malformed lines are skipped.</summary>
    public static IReadOnlyDictionary<string, string> Parse(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }

        foreach (var raw in ProcessRunnerExtensions.SplitLines(text))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            result[line[..eq].Trim()] = Unquote(line[(eq + 1)..].Trim());
        }

        return result;
    }

    /// <summary>Splits a space-separated list value such as ID_LIKE="rhel centos fedora".</summary>
    public static IReadOnlyList<string> SplitList(string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] : value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
        {
            var quote = value[0];
            var inner = value[1..^1];
            if (quote == '\'')
            {
                return inner;
            }

            var sb = new StringBuilder(inner.Length);
            for (var i = 0; i < inner.Length; i++)
            {
                if (inner[i] == '\\' && i + 1 < inner.Length && inner[i + 1] is '"' or '\\' or '$' or '`')
                {
                    i++;
                }

                sb.Append(inner[i]);
            }

            return sb.ToString();
        }

        return value;
    }
}
