using System.Text;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>
/// Splits and builds Windows command lines with the same rules as CommandLineToArgvW and the Microsoft
/// C runtime, so vendor install commands from catalogs ("setup.exe /s", "\"C:\Program Files\x\a.exe\" -q",
/// "cmd /c ...") are read the way Windows would read them.
/// </summary>
internal static class CommandLine
{
    /// <summary>
    /// Splits a command line. When <paramref name="firstIsProgram"/> is true the first token follows the
    /// program-name rule: quotes only group, and backslashes are always literal (so "C:\dir\" works).
    /// Later tokens follow the argument rules: 2n backslashes + quote give n backslashes and toggle quoting,
    /// 2n+1 backslashes + quote give n backslashes and a literal quote, and "" inside quotes is a literal quote.
    /// </summary>
    public static IReadOnlyList<string> Split(string? commandLine, bool firstIsProgram = true)
    {
        var args = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return args;
        }

        var text = commandLine.AsSpan();
        var i = 0;
        if (firstIsProgram)
        {
            SkipWhitespace(text, ref i);
            var program = new StringBuilder();
            var quoted = false;
            for (; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '"')
                {
                    quoted = !quoted;
                }
                else if (!quoted && IsWhitespace(c))
                {
                    break;
                }
                else
                {
                    program.Append(c);
                }
            }

            args.Add(program.ToString());
        }

        while (true)
        {
            SkipWhitespace(text, ref i);
            if (i >= text.Length)
            {
                break;
            }

            var arg = new StringBuilder();
            var quoted = false;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == '\\')
                {
                    var start = i;
                    while (i < text.Length && text[i] == '\\')
                    {
                        i++;
                    }

                    var slashes = i - start;
                    if (i < text.Length && text[i] == '"')
                    {
                        arg.Append('\\', slashes / 2);
                        if (slashes % 2 == 1)
                        {
                            arg.Append('"');
                            i++;
                        }
                    }
                    else
                    {
                        arg.Append('\\', slashes);
                    }
                }
                else if (c == '"')
                {
                    if (quoted && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        arg.Append('"');
                        i += 2;
                    }
                    else
                    {
                        quoted = !quoted;
                        i++;
                    }
                }
                else if (!quoted && IsWhitespace(c))
                {
                    break;
                }
                else
                {
                    arg.Append(c);
                    i++;
                }
            }

            args.Add(arg.ToString());
        }

        return args;
    }

    /// <summary>Quotes one argument so <see cref="Split"/> (and the C runtime) reads it back unchanged.</summary>
    public static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
        {
            return argument;
        }

        var sb = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                slashes++;
                continue;
            }

            if (c == '"')
            {
                sb.Append('\\', (slashes * 2) + 1);
            }
            else
            {
                sb.Append('\\', slashes);
            }

            slashes = 0;
            sb.Append(c);
        }

        sb.Append('\\', slashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>Joins arguments into one command-line string, quoting each as needed.</summary>
    public static string Join(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(Quote));

    private static void SkipWhitespace(ReadOnlySpan<char> text, ref int i)
    {
        while (i < text.Length && IsWhitespace(text[i]))
        {
            i++;
        }
    }

    private static bool IsWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n';
}
