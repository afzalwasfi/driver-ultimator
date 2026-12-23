namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// Finds command-line tools (lspci, fwupdmgr, pkexec, ...) by checking PATH and the usual
/// system directories. Only checks for files, so it is safe to call from synchronous code.
/// </summary>
internal sealed class ToolLocator
{
    private static readonly string[] StandardDirectories =
        ["/usr/local/sbin", "/usr/local/bin", "/usr/sbin", "/usr/bin", "/sbin", "/bin", "/usr/libexec", "/usr/lib/fwupd", "/usr/libexec/fwupd"];

    private readonly ILinuxFileSystem _fs;
    private readonly IReadOnlyList<string> _directories;

    /// <param name="fs">File system to look in.</param>
    /// <param name="pathVariable">The PATH value. Only absolute Unix entries are used.</param>
    public ToolLocator(ILinuxFileSystem fs, string? pathVariable)
    {
        _fs = fs;
        var fromPath = (pathVariable ?? string.Empty)
            .Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p.StartsWith('/'));
        _directories = [.. fromPath.Concat(StandardDirectories).Select(d => d.TrimEnd('/')).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Locator for the real system (or a fake root), using this process's PATH.</summary>
    public static ToolLocator ForRoot(ILinuxFileSystem fs) => new(fs, Environment.GetEnvironmentVariable("PATH"));

    /// <summary>Absolute Linux path of the tool, or null when it is not installed.</summary>
    public string? Find(string name)
    {
        foreach (var dir in _directories)
        {
            var candidate = dir + "/" + name;
            if (_fs.FileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public bool Exists(string name) => Find(name) is not null;
}
