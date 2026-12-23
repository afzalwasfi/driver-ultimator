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
    /// Start of every message pkexec prints when it refuses ("Not authorized", "Request dismissed",
    /// "No authentication agent found"). Without it, a 126 or 127 came from the program pkexec ran
    /// (env, for one, exits 127 when the program it should start is missing).
    /// </summary>
    public const string PkexecRefusalPrefix = "Error executing command as another user";

    /// <summary>pkexec's message when no polkit agent runs in the session to show the password prompt.</summary>
    public const string PkexecNoAgent = "No authentication agent found";

    /// <summary>
    /// dpkg options so a changed configuration file never stops the install with a question: keep the
    /// user's file unless dpkg has a safe default. Without a terminal, dpkg fails at that question.
    /// </summary>
    private static readonly string[] AptConffileOptions = ["-o", "Dpkg::Options::=--force-confdef", "-o", "Dpkg::Options::=--force-confold"];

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

        // apt and dpkg must never stop to ask a question: nobody can answer it. DEBIAN_FRONTEND covers
        // debconf; the dpkg options cover configuration file prompts, which debconf does not handle.
        if (IsApt(argv[0]))
        {
            full.InsertRange(1, AptConffileOptions);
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
