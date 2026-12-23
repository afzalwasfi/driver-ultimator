using System.Collections.Concurrent;
using System.Xml.Linq;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// Lenovo's official per-model catalog (the one Lenovo System Update and Update Retriever use),
/// keyed by the four-character machine type.
/// </summary>
public sealed class LenovoCatalogSource : IDriverSource
{
    /// <summary>Authenticode subject of Lenovo packages ("CN=Lenovo, O=Lenovo, ...").</summary>
    public const string Signer = "Lenovo";

    internal const int Concurrency = 6;

    private readonly IAppLog _log;
    private readonly CatalogCache _cache;

    public LenovoCatalogSource(HttpClient http, IProcessRunner runner, IAppLog log, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(log);
        _ = runner;
        _log = log;
        _cache = new CatalogCache(http, cacheDirectory);
    }

    public string Id => "lenovo";

    public string DisplayName => "Lenovo official catalog";

    public bool IsSupported(SystemInfo system) =>
        system.Os == OsFamily.Windows &&
        system.Manufacturer?.Trim().StartsWith("LENOVO", StringComparison.OrdinalIgnoreCase) == true;

    public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(
        SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        var machineType = system.LenovoMachineType?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(machineType) || machineType.Length != 4 || !machineType.All(char.IsAsciiLetterOrDigit))
        {
            _log.Warn("lenovo: the machine type is unknown, so the Lenovo catalog cannot be used.");
            return [];
        }

        var catalogUrl = CatalogUrl(machineType, system);
        status?.Report("Downloading the Lenovo catalog");
        XDocument catalog;
        try
        {
            catalog = await LoadAsync(_cache, catalogUrl, CatalogCacheKey(catalogUrl), null, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            _log.Info($"lenovo: Lenovo has no catalog for machine type {machineType} ({catalogUrl}).");
            return [];
        }

        var refs = LenovoCatalog.ParseCatalog(catalog);
        var parsedDevices = ParsedDevice.From(devices);
        var target = new LenovoTarget(WindowsCatalogHelpers.IsWindows11(system), system.WindowsBuild, parsedDevices);
        status?.Report($"Reading {refs.Count} Lenovo package descriptions");

        var offers = new ConcurrentBag<DriverOffer>();
        var read = 0;
        var notApplicable = 0;
        await Parallel.ForEachAsync(
            refs,
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = ct },
            async (packageRef, token) =>
            {
                var package = await LoadPackageAsync(_cache, _log, packageRef, token).ConfigureAwait(false);
                if (package is null)
                {
                    return;
                }

                Interlocked.Increment(ref read);
                if (LenovoCatalog.Applies(package, target) == false)
                {
                    // Another Windows build, or hardware this PC does not have (Lenovo's own Dependencies rules).
                    Interlocked.Increment(ref notApplicable);
                    return;
                }

                foreach (var device in LenovoCatalog.MatchingDevices(package, parsedDevices))
                {
                    if (LenovoCatalog.ToOffer(package, packageRef.Category, device, Id, DisplayName) is { } offer)
                    {
                        offers.Add(offer);
                    }
                }
            }).ConfigureAwait(false);

        if (refs.Count > 0 && read == 0)
        {
            // Every descriptor failed (offline halfway, or the server is refusing): saying "no updates" would be wrong.
            throw new HttpRequestException($"None of the {refs.Count} Lenovo package descriptions could be read; see the log for each one.");
        }

        var result = WindowsCatalogHelpers.NewestPerDevice(offers);
        _log.Info($"lenovo: {read} of {refs.Count} packages read, {notApplicable} not for this PC, {result.Count} offers.");
        return result;
    }

    /// <summary>{MT}_Win10.xml, or {MT}_Win11.xml from build 22000 on.</summary>
    internal static Uri CatalogUrl(string machineType, SystemInfo system) =>
        new($"https://download.lenovo.com/catalog/{machineType}_{(WindowsCatalogHelpers.IsWindows11(system) ? "Win11" : "Win10")}.xml");

    /// <summary>Where a model catalog ({MT}_Win10.xml or {MT}_Win11.xml) is kept in the cache folder.</summary>
    internal static string CatalogCacheKey(Uri catalogUrl) => $"lenovo/{WindowsHttp.FileNameOf(catalogUrl)}";

    /// <summary>
    /// Downloads (or reads from the cache) and parses one package descriptor, checked against the SHA-256 the
    /// catalog lists. A descriptor that cannot be read or fails the check is logged and gives null.
    /// </summary>
    internal static async Task<LenovoPackage?> LoadPackageAsync(CatalogCache cache, IAppLog log, LenovoPackageRef packageRef, CancellationToken ct)
    {
        try
        {
            // Cached by checksum: a changed descriptor gets a new checksum in the catalog and so a new file.
            var key = packageRef.Sha256 is null
                ? $"lenovo/packages/{WindowsHttp.FileNameOf(packageRef.Location)}"
                : $"lenovo/packages/{packageRef.Sha256.ToLowerInvariant()}.xml";
            XDocument doc;
            try
            {
                doc = await LoadAsync(cache, packageRef.Location, key, packageRef.Sha256, ct).ConfigureAwait(false);
            }
            catch (InvalidDataException first) when (packageRef.Sha256 is not null)
            {
                // Lenovo's download servers sometimes answer with an older copy of a descriptor for a few
                // minutes. Ask once more, past their cache; the checksum still has to match.
                log.Info($"lenovo: {packageRef.Location} did not match its checksum; asking again");
                await Task.Delay(StaleRetryDelay, ct).ConfigureAwait(false);
                try
                {
                    doc = await LoadAsync(cache, PastServerCache(packageRef.Location), key, packageRef.Sha256, ct).ConfigureAwait(false);
                }
                catch (Exception again) when (again is HttpRequestException or InvalidDataException)
                {
                    throw new InvalidDataException(first.Message + " Asking again didn't help.", again);
                }
            }

            return LenovoCatalog.ParsePackage(doc, packageRef.Location);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or System.Xml.XmlException or IOException ||
                                   (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // A timed-out request (HttpClient reports it as a cancellation nobody asked for) or a cache file
            // that cannot be written costs this one package, not the whole Lenovo catalog.
            log.Warn($"lenovo: skipped {packageRef.Location}: {ex.Message}");
            return null;
        }
    }

    private static readonly TimeSpan StaleRetryDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>The same file with a one-off query, so a server cache holding an old copy passes the request on.</summary>
    internal static Uri PastServerCache(Uri url) =>
        new UriBuilder(url) { Query = "nocache=" + Guid.NewGuid().ToString("N") }.Uri;

    /// <summary>Downloads (or reads from the cache) and parses an XML file.</summary>
    internal static async Task<XDocument> LoadAsync(CatalogCache cache, Uri url, string cacheKey, string? sha256, CancellationToken ct)
    {
        var path = await cache.GetFileAsync(url, cacheKey, ct, sha256).ConfigureAwait(false);
        var stream = File.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            return await XDocument.LoadAsync(stream, LoadOptions.None, ct).ConfigureAwait(false);
        }
    }
}
