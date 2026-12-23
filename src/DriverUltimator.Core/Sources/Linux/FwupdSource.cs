using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Core.Sources.Linux;

/// <summary>
/// Device firmware from the Linux Vendor Firmware Service through fwupd. fwupd downloads and
/// verifies the signed firmware itself, so offers carry no download.
/// </summary>
public sealed class FwupdSource : IDriverSource
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    private readonly IProcessRunner _runner;
    private readonly IAppLog _log;
    private readonly ToolLocator _tools;

    /// <param name="runner">Runs fwupdmgr.</param>
    /// <param name="log">Receives a note when there is nothing to update.</param>
    /// <param name="rootPath">Root of the file tree in which to look for fwupdmgr; "/" on a real system.</param>
    public FwupdSource(IProcessRunner runner, IAppLog log, string rootPath = "/")
        : this(runner, log, ToolLocator.ForRoot(new RootedFileSystem(rootPath)))
    {
    }

    internal FwupdSource(IProcessRunner runner, IAppLog log, ToolLocator tools)
    {
        _runner = runner;
        _log = log;
        _tools = tools;
    }

    public string Id => "fwupd";

    public string DisplayName => "Device firmware (LVFS)";

    public bool IsSupported(SystemInfo system) => system.Os == OsFamily.Linux && _tools.Exists("fwupdmgr");

    public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        status?.Report("Asking fwupd for firmware updates");

        // The --no-*-check flags stop fwupdmgr from asking questions nobody can answer.
        var result = await _runner.RunAsync(
            _tools.Find("fwupdmgr") ?? "fwupdmgr",
            ["get-updates", "--json", "--no-unreported-check", "--no-metadata-check"],
            Timeout,
            ct).ConfigureAwait(false);

        // Exit code 2 means "nothing to do".
        if (result.ExitCode == 2 || (FwupdParser.IsNothingToDoText(result.StandardError) && !result.StandardOutput.Contains("\"Releases\"", StringComparison.Ordinal)))
        {
            _log.Info("fwupd: no firmware updates available");
            return [];
        }

        IReadOnlyList<FwupdUpdate> updates;
        try
        {
            updates = FwupdParser.Parse(result.StandardOutput);
        }
        catch (InvalidDataException) when (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"fwupdmgr failed with exit code {result.ExitCode}: {result.StandardError.Trim()}");
        }

        return [.. updates.Select(ToOffer)];
    }

    internal DriverOffer ToOffer(FwupdUpdate u)
    {
        var details = new List<string>();
        if (u.Summary is not null)
        {
            details.Add(u.Summary);
        }

        if (u.InstalledVersion is not null)
        {
            details.Add($"Installed version: {u.InstalledVersion}.");
        }

        if (u.Description is not null)
        {
            details.Add(u.Description);
        }

        return new DriverOffer
        {
            SourceId = Id,
            SourceName = DisplayName,
            Title = u.DeviceVendor is not null && !u.DeviceName.StartsWith(u.DeviceVendor, StringComparison.OrdinalIgnoreCase)
                ? $"{u.DeviceVendor} {u.DeviceName}"
                : u.DeviceName,
            Version = u.Version,
            NewerThanInstalled = true,
            ReleaseDate = u.ReleaseDate,
            DeviceInstanceId = null,
            Category = "Firmware",
            Description = details.Count == 0 ? null : string.Join("\n", details),
            Install = new InstallSpec { Method = InstallMethod.LinuxCommand, Command = ["fwupdmgr", "update", "-y", "--no-reboot-check", u.DeviceId] },
            DetailsUrl = u.Homepage,
            MayRequireReboot = true,
            IsFirmware = true,
        };
    }
}
