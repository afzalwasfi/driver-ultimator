using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Core.Sources.Linux;

/// <summary>
/// Ubuntu's recommended additional drivers (NVIDIA, Broadcom Wi-Fi, ...) from <c>ubuntu-drivers devices</c>,
/// installed from the Ubuntu archive with apt.
/// </summary>
public sealed class UbuntuDriversSource : IDriverSource
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private readonly IProcessRunner _runner;
    private readonly IAppLog _log;
    private readonly ToolLocator _tools;

    /// <param name="runner">Runs ubuntu-drivers, dpkg-query and apt-cache.</param>
    /// <param name="log">Receives notes about skipped packages.</param>
    /// <param name="rootPath">Root of the file tree in which to look for ubuntu-drivers; "/" on a real system.</param>
    public UbuntuDriversSource(IProcessRunner runner, IAppLog log, string rootPath = "/")
        : this(runner, log, ToolLocator.ForRoot(new RootedFileSystem(rootPath)))
    {
    }

    internal UbuntuDriversSource(IProcessRunner runner, IAppLog log, ToolLocator tools)
    {
        _runner = runner;
        _log = log;
        _tools = tools;
    }

    public string Id => "ubuntu-drivers";

    public string DisplayName => "Ubuntu additional drivers";

    public bool IsSupported(SystemInfo system) => system.Os == OsFamily.Linux && _tools.Exists("ubuntu-drivers");

    public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        status?.Report("Asking Ubuntu for recommended drivers");
        var result = await _runner.RunAsync(_tools.Find("ubuntu-drivers") ?? "ubuntu-drivers", ["devices"], Timeout, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"ubuntu-drivers failed with exit code {result.ExitCode}: {(result.StandardError + " " + result.StandardOutput).Trim()}");
        }

        var offers = new List<DriverOffer>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in UbuntuDriversParser.Parse(result.StandardOutput))
        {
            foreach (var driver in device.Drivers.Where(d => d.IsRecommended))
            {
                if (!seen.Add(driver.Package))
                {
                    continue;
                }

                if (await IsInstalledAsync(driver.Package, ct).ConfigureAwait(false))
                {
                    continue;
                }

                var candidate = await CandidateAsync(driver.Package, ct).ConfigureAwait(false);
                if (candidate is null)
                {
                    _log.Info($"ubuntu-drivers: {driver.Package} is recommended but apt has no installable version; skipped");
                    continue;
                }

                offers.Add(ToOffer(device, driver, candidate));
            }
        }

        return offers;
    }

    internal DriverOffer ToOffer(UbuntuDriverDevice device, UbuntuDriverPackage driver, string candidate)
    {
        var forWhat = string.Join(' ', new[] { device.Vendor, device.Model }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var isNvidia = driver.Package.Contains("nvidia", StringComparison.OrdinalIgnoreCase);
        return new DriverOffer
        {
            SourceId = Id,
            SourceName = DisplayName,
            Title = forWhat.Length == 0 ? driver.Package : $"{driver.Package} for {forWhat}",
            Version = candidate,
            NewerThanInstalled = true,
            DeviceInstanceId = device.PciSlot is null ? null : "pci:" + device.PciSlot,
            Category = isNvidia ? "Graphics" : "Driver",
            Description = $"Ubuntu recommends this driver package ({string.Join(", ", driver.Tags)}).",
            Install = new InstallSpec { Method = InstallMethod.LinuxCommand, Command = ["apt-get", "install", "-y", driver.Package] },
            MayRequireReboot = true,
        };
    }

    private async Task<bool> IsInstalledAsync(string package, CancellationToken ct)
    {
        var result = await _runner.TryRunAsync("dpkg-query", ["-W", "-f=${Status}", package], Timeout, ct).ConfigureAwait(false);
        return result is { ExitCode: 0 } && IsInstalledStatus(result.StandardOutput);
    }

    /// <summary>
    /// dpkg's Status is "want error-flag state", e.g. "install ok installed". A package on hold reads
    /// "hold ok installed" and is installed too; "deinstall ok config-files" is not. A package installed
    /// for two architectures prints two statuses run together, so this looks for the state anywhere.
    /// </summary>
    internal static bool IsInstalledStatus(string status) => status.Contains(" ok installed", StringComparison.Ordinal);

    private async Task<string?> CandidateAsync(string package, CancellationToken ct)
    {
        var result = await _runner.TryRunAsync("apt-cache", ["policy", package], Timeout, ct).ConfigureAwait(false);
        return result is { ExitCode: 0 } ? UpgradableListParsers.ParseAptCandidate(result.StandardOutput) : null;
    }
}
