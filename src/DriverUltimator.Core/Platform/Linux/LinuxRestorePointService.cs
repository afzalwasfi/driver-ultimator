using System.ComponentModel;
using System.Globalization;
using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// Linux has no system restore point. The nearest thing is a Timeshift snapshot, taken before
/// installing when Timeshift is installed; without Timeshift the option is not offered at all.
/// Timeshift must already be set up (snapshot device chosen), or the snapshot fails and is logged.
/// </summary>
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

        // --scripted: when Timeshift has no snapshot device set up, it otherwise asks for one on stdin and
        // waits; scripted, it fails at once and says why.
        var command = PrivilegedCommand.Build(["timeshift", "--create", "--comments", description, "--tags", "O", "--scripted"], _isRoot(), _tools);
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

            // Timeshift writes its reasons ("Select backup device", ...) to stdout as well as stderr.
            var why = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
            _log.Warn($"Timeshift did not create a snapshot (exit code {result.ExitCode.ToString(CultureInfo.InvariantCulture)}). {why.Trim()}".TrimEnd());
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or TimeoutException)
        {
            _log.Warn($"Timeshift could not be run: {ex.Message}");
            return false;
        }
    }
}
