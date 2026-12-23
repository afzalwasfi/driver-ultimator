namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// Read-only access to Linux paths such as "/etc/os-release" or "/sys/bus/pci/devices".
/// Lets tests swap in a fake tree, because sysfs names contain colons that Windows cannot store.
/// </summary>
internal interface ILinuxFileSystem
{
    /// <summary>Reads a whole file, or returns null when it is missing or unreadable.</summary>
    string? ReadAllText(string path);

    bool FileExists(string path);

    bool DirectoryExists(string path);

    /// <summary>Names (not paths) of the entries in a directory, or an empty list when it is missing.</summary>
    IReadOnlyList<string> ListDirectory(string path);

    /// <summary>
    /// For a symbolic link such as sysfs "driver", the last segment of its target ("i915"),
    /// or null when the path is not a link.
    /// </summary>
    string? ReadLinkTargetName(string path);
}

/// <summary>Maps absolute Linux paths under a root directory ("/" on a real system).</summary>
internal sealed class RootedFileSystem(string rootPath) : ILinuxFileSystem
{
    public string RootPath { get; } = rootPath;

    public string? ReadAllText(string path)
    {
        try
        {
            var full = Map(path);
            return File.Exists(full) ? File.ReadAllText(full) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool FileExists(string path) => File.Exists(Map(path));

    public bool DirectoryExists(string path) => Directory.Exists(Map(path));

    public IReadOnlyList<string> ListDirectory(string path)
    {
        try
        {
            var full = Map(path);
            if (!Directory.Exists(full))
            {
                return [];
            }

            return [.. Directory.EnumerateFileSystemEntries(full).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public string? ReadLinkTargetName(string path)
    {
        try
        {
            // sysfs "driver" links point at directories; ask both ways so either kind resolves.
            var full = Map(path);
            var target = new FileInfo(full).LinkTarget ?? new DirectoryInfo(full).LinkTarget;
            if (string.IsNullOrEmpty(target))
            {
                return null;
            }

            var name = target.TrimEnd('/', '\\');
            var slash = name.LastIndexOfAny(['/', '\\']);
            return slash >= 0 ? name[(slash + 1)..] : name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Turns "/etc/os-release" into a path under <see cref="RootPath"/>.</summary>
    public string Map(string linuxPath)
    {
        var segments = linuxPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return Path.Combine([RootPath, .. segments]);
    }
}
