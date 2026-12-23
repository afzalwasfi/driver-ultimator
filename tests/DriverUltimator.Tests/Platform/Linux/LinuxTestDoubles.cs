using System.ComponentModel;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Tests.Platform.Linux;

/// <summary>
/// Answers commands from canned output, keyed by "tool arg1 arg2". Unknown commands throw
/// <see cref="Win32Exception"/>, exactly like <c>Process.Start</c> does for a missing program.
/// </summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Dictionary<string, ProcessResult> _responses = new(StringComparer.Ordinal);

    public List<(string FileName, IReadOnlyList<string> Arguments, TimeSpan Timeout)> Calls { get; } = [];

    public FakeProcessRunner On(string commandLine, string stdout, int exitCode = 0, string stderr = "")
    {
        _responses[commandLine] = new ProcessResult(exitCode, stdout, stderr);
        return this;
    }

    public IEnumerable<string> CommandLines => Calls.Select(c => Key(c.FileName, c.Arguments));

    public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null)
    {
        ct.ThrowIfCancellationRequested();
        Calls.Add((fileName, arguments, timeout));
        var key = Key(fileName, arguments);
        if (_responses.TryGetValue(key, out var result))
        {
            return Task.FromResult(result);
        }

        throw new Win32Exception(2, $"An error occurred trying to start process '{fileName}'. No such file or directory");
    }

    private static string Key(string fileName, IReadOnlyList<string> arguments)
    {
        var slash = fileName.LastIndexOf('/');
        var name = slash >= 0 ? fileName[(slash + 1)..] : fileName;
        return string.Join(' ', [name, .. arguments]);
    }
}

/// <summary>In-memory Linux file tree. Holds sysfs names with colons, which Windows cannot store on disk.</summary>
internal sealed class FakeFileSystem : ILinuxFileSystem
{
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _links = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirs = new(StringComparer.Ordinal) { "/" };

    public FakeFileSystem File(string path, string content)
    {
        _files[path] = content;
        AddParents(path);
        return this;
    }

    /// <summary>Adds a symbolic link, e.g. ("/sys/bus/pci/devices/0000:00:02.0/driver", "../../../bus/pci/drivers/i915").</summary>
    public FakeFileSystem Link(string path, string target)
    {
        _links[path] = target;
        AddParents(path);
        return this;
    }

    public FakeFileSystem Tool(string path) => File(path, "#!/bin/sh");

    public string? ReadAllText(string path) => _files.GetValueOrDefault(path);

    public bool FileExists(string path) => _files.ContainsKey(path);

    public bool DirectoryExists(string path) => _dirs.Contains(path.TrimEnd('/') is { Length: > 0 } p ? p : "/");

    public IReadOnlyList<string> ListDirectory(string path)
    {
        var prefix = path.TrimEnd('/') + "/";
        return [.. _files.Keys.Concat(_links.Keys).Concat(_dirs)
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal) && p.Length > prefix.Length)
            .Select(p => p[prefix.Length..].Split('/')[0])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    public string? ReadLinkTargetName(string path) =>
        _links.TryGetValue(path, out var target) ? target.TrimEnd('/').Split('/')[^1] : null;

    private void AddParents(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < parts.Length; i++)
        {
            _dirs.Add("/" + string.Join('/', parts.Take(i)));
        }
    }
}

/// <summary>Collects log lines for assertions.</summary>
internal sealed class ListLog : IAppLog
{
    public List<string> Lines { get; } = [];

    public void Info(string message) => Lines.Add("INFO " + message);

    public void Warn(string message) => Lines.Add("WARN " + message);

    public void Error(string message, Exception? exception = null) => Lines.Add("ERROR " + message + (exception is null ? string.Empty : " " + exception.Message));
}

internal static class LinuxTestSystems
{
    public static SystemInfo Ubuntu { get; } = new()
    {
        Os = OsFamily.Linux,
        OsName = "Ubuntu 24.04.1 LTS",
        OsVersion = "6.8.0-49-generic",
        Architecture = "x64",
        LinuxDistroId = "ubuntu",
        LinuxDistroLike = ["debian"],
        LinuxDistroVersion = "24.04",
    };

    public static SystemInfo Windows { get; } = new() { Os = OsFamily.Windows, OsName = "Windows 11", OsVersion = "10.0.26100", Architecture = "x64" };
}
