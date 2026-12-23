namespace DriverUltimator.Cli;

internal enum CliCommand
{
    Help,
    Version,
    Scan,
    Find,
    Download,
}

/// <summary>A parsed command line. <see cref="Parse"/> never throws: bad input comes back as an error message.</summary>
internal sealed record CliArguments(CliCommand Command)
{
    /// <summary>The words after find or download, joined with single spaces.</summary>
    public string? Query { get; init; }

    public bool Json { get; init; }

    public string? To { get; init; }

    public bool IncludeFirmware { get; init; }

    /// <summary>Built-in sample data instead of this PC and the network.</summary>
    public bool Demo { get; init; }

    public static (CliArguments? Arguments, string? Error) Parse(IReadOnlyList<string> args)
    {
        if (args.Any(a => a is "-h" or "--help" or "-?" or "/?"))
        {
            return (new CliArguments(CliCommand.Help), null);
        }

        if (args.Any(a => a is "--version"))
        {
            return (new CliArguments(CliCommand.Version), null);
        }

        if (args.Count == 0)
        {
            return (null, "No command given.");
        }

        var command = args[0].ToLowerInvariant() switch
        {
            "scan" => CliCommand.Scan,
            "find" => CliCommand.Find,
            "download" => CliCommand.Download,
            "help" => CliCommand.Help,
            _ => (CliCommand?)null,
        };
        if (command is null)
        {
            return (null, args[0].Equals("install", StringComparison.OrdinalIgnoreCase)
                ? "There is no install command in this version. Use the Driver Ultimator app to install drivers."
                : $"Unknown command '{args[0]}'.");
        }

        bool json = false, firmware = false, demo = false;
        string? to = null;
        var words = new List<string>();
        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--json":
                    json = true;
                    break;
                case "--include-firmware":
                    firmware = true;
                    break;
                case "--demo":
                    demo = true;
                    break;
                case "--to":
                    if (i + 1 >= args.Count || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        return (null, "--to needs a folder.");
                    }

                    to = args[++i];
                    break;
                case "--":
                    words.AddRange(args.Skip(i + 1));
                    i = args.Count;
                    break;
                default:
                    if (arg.StartsWith("--to=", StringComparison.Ordinal))
                    {
                        to = arg["--to=".Length..];
                        if (string.IsNullOrWhiteSpace(to))
                        {
                            return (null, "--to needs a folder.");
                        }
                    }
                    else if (arg.StartsWith('-') && arg.Length > 1)
                    {
                        return (null, $"Unknown option '{arg}'.");
                    }
                    else
                    {
                        words.Add(arg);
                    }

                    break;
            }
        }

        var query = words.Count == 0 ? null : string.Join(' ', words);
        var parsed = new CliArguments(command.Value) { Query = query, Json = json, To = to, IncludeFirmware = firmware, Demo = demo };
        return (parsed, Validate(parsed));
    }

    private static string? Validate(CliArguments a) => a.Command switch
    {
        CliCommand.Scan when a.Query is not null => $"scan takes no search text ('{a.Query}').",
        CliCommand.Find when string.IsNullOrWhiteSpace(a.Query) => "find needs a PC model, model key, device name or hardware ID.",
        CliCommand.Download when string.IsNullOrWhiteSpace(a.Query) => "download needs a PC model, model key, device name or hardware ID.",
        CliCommand.Download when a.To is null => "download needs --to <folder>.",
        CliCommand.Download when a.Json => "--json works with scan and find.",
        not CliCommand.Download when a.To is not null => "--to works with download only.",
        not CliCommand.Download when a.IncludeFirmware => "--include-firmware works with download only.",
        _ => null,
    };
}
