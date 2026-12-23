using System.Globalization;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// NVIDIA's own driver lookup (the service GeForce Experience uses) for GeForce/RTX display adapters.
/// NVIDIA's version scheme (621.47) differs from the Windows one (32.0.16.2147), so this source
/// decides <see cref="DriverOffer.NewerThanInstalled"/> itself.
/// </summary>
public sealed class NvidiaSource : IDriverSource
{
    /// <summary>Authenticode subject of NVIDIA driver packages.</summary>
    public const string Signer = "NVIDIA Corporation";

    private const string NvidiaVendorId = "10DE";
    private const string LookupUrl =
        "https://gfwsl.geforce.com/nvidia_web_services/controller.gfeclientcontent.NG.php/com.nvidia.services.GFEClientContent_NG.getDispDrvrByDevid/";

    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly IAppLog _log;

    public NvidiaSource(HttpClient http, IProcessRunner runner, IAppLog log, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(log);
        _ = runner;
        _ = cacheDirectory;
        _http = http;
        _log = log;
    }

    public string Id => "nvidia";

    public string DisplayName => "NVIDIA";

    public bool IsSupported(SystemInfo system) => system.Os == OsFamily.Windows;

    public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(
        SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        var gpus = devices.Where(IsNvidiaDisplay).ToList();
        if (gpus.Count == 0)
        {
            return [];
        }

        status?.Report("Asking NVIDIA for the latest driver");
        var offers = new List<DriverOffer>();
        foreach (var group in gpus.GroupBy(DeviceIdOf, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key is null)
            {
                continue;
            }

            var driver = await LookupAsync(group.Key, system.WindowsBuild ?? 0, ct).ConfigureAwait(false);
            if (driver is null)
            {
                continue;
            }

            if (driver.IsBeta)
            {
                _log.Info($"nvidia: skipping beta driver {driver.Version} for device {group.Key}.");
                continue;
            }

            offers.AddRange(group.Select(gpu => ToOffer(driver, gpu)));
        }

        return offers;
    }

    internal static bool IsNvidiaDisplay(DeviceInfo device) =>
        WindowsCatalogHelpers.IsClass(device, "Display") &&
        string.Equals(device.VendorId ?? Matching.HardwareId.TryParse(device.HardwareIds.FirstOrDefault())?.Vendor, NvidiaVendorId, StringComparison.OrdinalIgnoreCase);

    /// <summary>The lookup address for a PCI device ID ("1F99") on a Windows build.</summary>
    internal static Uri LookupUri(string deviceId, int build)
    {
        var json = "{\"dIDa\":[\"" + deviceId.ToUpperInvariant() + "_10DE\"],\"osC\":\"10.0\",\"osB\":\"" +
                   build.ToString(CultureInfo.InvariantCulture) +
                   "\",\"is6\":\"1\",\"lg\":\"1033\",\"iLp\":\"0\",\"prvMd\":\"0\",\"gcV\":\"3.27\",\"gIsB\":\"0\",\"dch\":\"1\",\"upCRD\":\"0\",\"isCRD\":\"0\"}";
        return new Uri(LookupUrl + Uri.EscapeDataString(json));
    }

    /// <summary>
    /// True when there is no proper driver yet (none, generic, or a problem); otherwise compares the installed
    /// driver converted to NVIDIA's scheme. An installed version that cannot be converted counts as older.
    /// </summary>
    internal static bool IsNewerThanInstalled(string offered, DeviceInfo device)
    {
        if (WindowsCatalogHelpers.NeedsDriver(device))
        {
            return true;
        }

        var installed = NvidiaVersion.FromWindowsVersion(device.DriverVersion);
        return installed is null || DriverVersion.Compare(offered, installed) > 0;
    }

    internal DriverOffer ToOffer(NvidiaDriver driver, DeviceInfo gpu) => new()
    {
        SourceId = Id,
        SourceName = DisplayName,
        Title = driver.Name,
        Version = driver.Version,
        NewerThanInstalled = IsNewerThanInstalled(driver.Version, gpu),
        ReleaseDate = driver.ReleaseDate,
        DeviceInstanceId = gpu.InstanceId,
        Category = "Graphics",
        Download = new DownloadSpec
        {
            Url = driver.DownloadUrl,
            FileName = WindowsHttp.FileNameOf(driver.DownloadUrl),
            ExpectedSigner = Signer,
        },
        Install = new InstallSpec { Method = InstallMethod.NvidiaSetup },
        DetailsUrl = driver.DetailsUrl,
    };

    private static string? DeviceIdOf(DeviceInfo device) =>
        device.ProductId ?? Matching.HardwareId.TryParse(device.HardwareIds.FirstOrDefault())?.Device;

    private async Task<NvidiaDriver?> LookupAsync(string deviceId, int build, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(QueryTimeout);
        try
        {
            using var request = WindowsHttp.Get(_http, LookupUri(deviceId, build));
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);

            // An unknown GPU gets HTTP 404 with a JSON body whose DriverAttributes is empty.
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode && !body.TrimStart().StartsWith('{'))
            {
                throw new HttpRequestException($"NVIDIA's driver lookup answered {(int)response.StatusCode} {response.ReasonPhrase}.", null, response.StatusCode);
            }

            var driver = NvidiaDriverResponse.Parse(body);
            if (driver is null)
            {
                _log.Info($"nvidia: NVIDIA lists no driver for device {deviceId}.");
            }

            return driver;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"NVIDIA's driver lookup did not answer within {QueryTimeout.TotalSeconds:0} seconds.");
        }
    }
}
