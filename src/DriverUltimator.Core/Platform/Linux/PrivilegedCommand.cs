namespace DriverUltimator.Core.Platform.Linux;

/// <summary>A program and its arguments, ready to hand to <see cref="Abstractions.IProcessRunner"/>.</summary>
internal sealed record CommandLine(string FileName, IReadOnlyList<string> Arguments)
{
    public override string ToString() => string.Join(' ', [FileName, .. Arguments]);
}

/// <summary>Builds the command that runs an argv as root: directly when already root, otherwise through pkexec.</summary>
internal static class PrivilegedCommand
{
    /// <summary>pkexec exit code when the user closed or cancelled the password dialog.</summary>
    public const int PkexecDismissed = 126;

    /// <summary>pkexec exit code when polkit refused the request or authentication failed.</summary>
    public const int PkexecNotAuthorized = 127;

    /// <summary>
    /// Returns the command to run, or null when not root and pkexec is not installed.
    /// The program is resolved to an absolute path, because pkexec runs with a minimal PATH.
    /// </summary>
    public static CommandLine? Build(IReadOnlyList<string> argv, bool isRoot, ToolLocator tools)
    {
        if (argv.Count == 0)
        {
            throw new ArgumentException("The command is empty.", nameof(argv));
        }

        var program = argv[0].StartsWith('/') ? argv[0] : tools.Find(argv[0]) ?? argv[0];
        List<string> full = [program, .. argv.Skip(1)];

        // apt and dpkg must never stop to ask a question: nobody can answer it.
        if (IsApt(argv[0]))
        {
            full.InsertRange(0, [tools.Find("env") ?? "/usr/bin/env", "DEBIAN_FRONTEND=noninteractive"]);
        }

        if (isRoot)
        {
            return new CommandLine(full[0], full[1..]);
        }

        var pkexec = tools.Find("pkexec");
        return pkexec is null ? null : new CommandLine(pkexec, full);
    }

    private static bool IsApt(string program)
    {
        var name = program[(program.LastIndexOf('/') + 1)..];
        return name is "apt-get" or "apt";
    }
}
