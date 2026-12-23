using System.Collections.Concurrent;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// The Microsoft Update Catalog: drivers that chip makers (Intel, AMD, Realtek and others) publish to
/// Microsoft, searched by hardware ID. A newest-wins fallback for any vendor. The engine keeps whichever
/// offer is newest across all sources.
/// </summary>
public sealed class MicrosoftUpdateCatalogSource : IDriverSource
{
    /// <summary>At most this many searches per scan, so a scan stays polite and quick.</summary>
    internal const int MaxQueries = 40;

    internal const int Concurrency = 4;

    private const string BaseUrl = "https://catalog.update.microsoft.com/";
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly IAppLog _log;

    public MicrosoftUpdateCatalogSource(HttpClient http, IProcessRunner runner, IAppLog log, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(log);
        _ = runner;
        _ = cacheDirectory;
        _http = http;
        _log = log;
    }

    public string Id => "mucatalog";

    public string DisplayName => "Microsoft Update Catalog";

    public bool IsSupported(SystemInfo system) => system.Os == OsFamily.Windows;

    public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(
        SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        var build = system.WindowsBuild ?? 0;
        var plan = PlanQueries(devices);
        if (plan.Count == 0)
        {
            return [];
        }

        var queries = plan.SelectMany(p => p.Queries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        status?.Report($"Searching the Microsoft Update Catalog ({queries.Count} searches)");
        var results = new ConcurrentDictionary<string, IReadOnlyList<MuCatalogRow>?>(StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(
            queries,
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = ct },
            async (query, token) => results[query] = await SearchAsync(query, token).ConfigureAwait(false)).ConfigureAwait(false);

        if (results.Values.All(r => r is null))
        {
            throw new HttpRequestException("The Microsoft Update Catalog could not be reached. Check the internet connection and try again.");
        }

        var chosen = new List<(DeviceInfo Device, MuCatalogRow Row)>();
        foreach (var (device, deviceQueries) in plan)
        {
            var rows = deviceQueries
                .SelectMany(q => results.GetValueOrDefault(q) ?? [])
                .DistinctBy(r => r.UpdateId, StringComparer.OrdinalIgnoreCase);
            var row = MuCatalogSelection.Choose(rows, device, build, system.Architecture);
            if (row is not null)
            {
                chosen.Add((device, row));
            }
        }

        // Resolve download links only for the chosen rows, once per update.
        var downloads = new ConcurrentDictionary<string, MuCatalogDownload?>(StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(
            chosen.Select(c => c.Row.UpdateId).Distinct(StringComparer.OrdinalIgnoreCase),
            new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = ct },
            async (updateId, token) => downloads[updateId] = await ResolveDownloadAsync(updateId, token).ConfigureAwait(false)).ConfigureAwait(false);

        var offers = new List<DriverOffer>();
        foreach (var (device, row) in chosen)
        {
            if (downloads.GetValueOrDefault(row.UpdateId) is { } download)
            {
                offers.Add(ToOffer(row, download, device.InstanceId));
            }
        }

        _log.Info($"mucatalog: {queries.Count} searches, {offers.Count} offers.");
        return offers;
    }

    /// <summary>
    /// Which devices to search for and with which terms, devices without a proper driver first, capped at
    /// <see cref="MaxQueries"/> distinct searches.
    /// </summary>
    internal static IReadOnlyList<(DeviceInfo Device, IReadOnlyList<string> Queries)> PlanQueries(IReadOnlyList<DeviceInfo> devices)
    {
        var plan = new List<(DeviceInfo, IReadOnlyList<string>)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = devices
            .Where(MuCatalogSelection.ShouldQuery)
            .OrderBy(d => WindowsCatalogHelpers.NeedsDriver(d) ? 0 : 1);
        foreach (var device in ordered)
        {
            var queries = MuCatalogSelection.QueriesFor(device);
            var extra = queries.Count(q => !used.Contains(q));
            if (queries.Count == 0 || used.Count + extra > MaxQueries)
            {
                continue;
            }

            used.UnionWith(queries);
            plan.Add((device, queries));
        }

        return plan;
    }

    internal static Uri SearchUrl(string hardwareId) => new(BaseUrl + "Search.aspx?q=" + Uri.EscapeDataString(hardwareId));

    internal static Uri DetailsUrl(string updateId) => new(BaseUrl + "ScopedViewInline.aspx?updateid=" + Uri.EscapeDataString(updateId));

    internal static DriverOffer ToOffer(MuCatalogRow row, MuCatalogDownload download, string instanceId) => new()
    {
        SourceId = "mucatalog",
        SourceName = "Microsoft Update Catalog",
        Title = row.Title,
        Version = row.Version!,
        ReleaseDate = row.LastUpdated,
        DeviceInstanceId = instanceId,
        Category = MuCatalogSelection.Category(row.Classification),
        Description = row.Products,
        IsFirmware = WindowsCatalogHelpers.LooksLikeFirmware(row.Classification),
        Download = new DownloadSpec
        {
            Url = download.Url,
            FileName = download.FileName,
            Sha256 = download.Sha256,
            Sha1 = download.Sha1,
            SizeBytes = row.SizeBytes,
            ExpectedSigner = "Microsoft",
        },
        Install = new InstallSpec { Method = InstallMethod.InfCab },
        DetailsUrl = DetailsUrl(row.UpdateId),
    };

    /// <summary>One search. Failures and timeouts are logged and give null, so one bad search skips only its device.</summary>
    private async Task<IReadOnlyList<MuCatalogRow>?> SearchAsync(string query, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(QueryTimeout);
        try
        {
            var html = await WindowsHttp.GetStringAsync(_http, SearchUrl(query), timeout.Token).ConfigureAwait(false);
            return MuCatalogSearchParser.Parse(html);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _log.Warn($"mucatalog: the search for {query} took longer than {QueryTimeout.TotalSeconds:0} seconds and was skipped.");
            return null;
        }
        catch (HttpRequestException ex)
        {
            _log.Warn($"mucatalog: the search for {query} failed: {ex.Message}");
            return null;
        }
    }

    private async Task<MuCatalogDownload?> ResolveDownloadAsync(string updateId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(QueryTimeout);
        try
        {
            using var request = WindowsHttp.Create(_http, HttpMethod.Post, new Uri(BaseUrl + "DownloadDialog.aspx"));
            request.Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("updateIDs", MuCatalogDownloadDialog.UpdateIdsJson(updateId))]);
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var html = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            var download = MuCatalogDownloadDialog.Parse(html);
            if (download is null)
            {
                _log.Warn($"mucatalog: no download link was listed for update {updateId}.");
            }

            return download;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _log.Warn($"mucatalog: looking up the download for update {updateId} timed out.");
            return null;
        }
        catch (HttpRequestException ex)
        {
            _log.Warn($"mucatalog: looking up the download for update {updateId} failed: {ex.Message}");
            return null;
        }
    }
}
