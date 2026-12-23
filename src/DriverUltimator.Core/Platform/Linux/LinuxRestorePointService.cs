using System.ComponentModel;
using System.Globalization;
using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>Takes a Timeshift snapshot before installing, when Timeshift is installed.</summary>
public sealed class LinuxRestorePointService : IRestorePointService
{
    private static readonly TimeSpan SnapshotTimeout = TimeSpan.FromMinutes(30);

    private readonly IProcessRunner _runner;
    private readonly IAppLog _log;
    private readonly ToolLocator _tools;
    private readonly Func<bool> _isRoot;

    /// <param name="runner">Runs pkexec and timeshift.</param>
    /// <param name="log">Receives the reason when no snapshot was taken.</param>
    /// <param name="rootPath">Root of the file tree in which to look for timeshift; "/" on a real system.</param>
    public LinuxRestorePointService(IProcessRunner runner, IAppLog log, string rootPath = "/")
        : this(runner, log, ToolLocator.ForRoot(new RootedFileSystem(rootPath)), RootCheck.IsRoot)
    {
    }

    internal LinuxRestorePointService(IProcessRunner runner, IAppLog log, ToolLocator tools, Func<bool> isRoot)
    {
        _runner = runner;
        _log = log;
        _tools = tools;
        _isRoot = isRoot;
    }

    public bool IsSupported => _tools.Exists("timeshift");

    public async Task<bool> CreateAsync(string description, CancellationToken ct)
    {
        if (!IsSupported)
        {
            _log.Info("Timeshift is not installed, so no snapshot was taken.");
            return false;
        }

        var command = PrivilegedCommand.Build(["timeshift", "--create", "--comments", description, "--tags", "O"], _isRoot(), _tools);
        if (command is null)
        {
            _log.Warn("A Timeshift snapshot needs administrator rights, but pkexec is not installed. No snapshot was taken.");
            return false;
        }

        try
        {
            var result = await _runner.RunAsync(command.FileName, command.Arguments, SnapshotTimeout, ct).ConfigureAwait(false);
            if (result.ExitCode == 0)
            {
                return true;
            }

            _log.Warn($"Timeshift did not create a snapshot (exit code {result.ExitCode.ToString(CultureInfo.InvariantCulture)}). {result.StandardError.Trim()}".TrimEnd());
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or TimeoutException)
        {
            _log.Warn($"Timeshift could not be run: {ex.Message}");
            return false;
        }
    }
}
