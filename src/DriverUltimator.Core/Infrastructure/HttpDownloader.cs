using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Infrastructure;

/// <summary>
/// Downloads a file over HTTPS (http:// links are upgraded) into a folder, streaming to "&lt;name&gt;.part" and moving it into place
/// only after the expected hash (SHA-256, else SHA-1, else MD5) matches. Retries transient network
/// and disk failures, and treats a connection that delivers no bytes for a while as stalled.
/// Works on every OS.
/// </summary>
public sealed class HttpDownloader : IDownloader
{
    private const int MaxRetries = 3;
    private const int BufferSize = 81920;
    private const long MinSizeSlack = 64L * 1024 * 1024;
    private const long MaxUnknownSize = 8L * 1024 * 1024 * 1024;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

    private readonly HttpClient _http;
    private readonly IAppLog _log;
    private readonly TimeSpan _stallTimeout;
    private readonly Func<int, TimeSpan> _backoff;
    private readonly Func<string, CancellationToken, Task>? _waitForNetwork;

    /// <summary>
    /// Creates a downloader with a 60-second stall limit and 2, 4, 8 second retry delays. Before each
    /// retry it also waits (up to 90 seconds) for the download host to resolve again, because installing
    /// a network driver briefly takes the PC offline.
    /// </summary>
    public HttpDownloader(HttpClient http, IAppLog log)
        : this(http, log, TimeSpan.FromSeconds(60), attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt)), (host, ct) => WaitForHostAsync(host, log, ct))
    {
    }

    /// <summary>For tests: custom stall limit and retry delay (attempt number 1..3 in, delay out).</summary>
    internal HttpDownloader(HttpClient http, IAppLog log, TimeSpan stallTimeout, Func<int, TimeSpan> backoff, Func<string, CancellationToken, Task>? waitForNetwork = null)
    {
        _http = http;
        _log = log;
        _stallTimeout = stallTimeout;
        _backoff = backoff;
        _waitForNetwork = waitForNetwork;
    }

    /// <summary>Polls DNS for <paramref name="host"/> every 3 seconds for up to 90 seconds. Never throws for network errors.</summary>
    internal static async Task WaitForHostAsync(string host, IAppLog log, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        var logged = false;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var addresses = await System.Net.Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
                if (addresses.Length > 0)
                {
                    if (logged)
                    {
                        log.Info($"The connection to {host} is back.");
                    }

                    return;
                }
            }
            catch (System.Net.Sockets.SocketException)
            {
                // Still offline, e.g. a network adapter is restarting after a driver install.
            }

            if (!logged)
            {
                log.Warn($"{host} cannot be reached. Waiting up to 90 seconds for the network to come back.");
                logged = true;
            }

            await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
    }

    public async Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateFileName(spec.FileName);
        Directory.CreateDirectory(destinationDirectory);

        var destination = Path.Combine(destinationDirectory, spec.FileName);
        var expected = ExpectedHash.From(spec);

        if (expected is not null && File.Exists(destination))
        {
            if (await expected.MatchesFileAsync(destination, ct).ConfigureAwait(false))
            {
                var length = new FileInfo(destination).Length;
                _log.Info($"{spec.FileName} is already downloaded and its {expected.Name} matches; skipping the download.");
                progress?.Report(new DownloadProgress(length, length));
                return destination;
            }

            _log.Info($"{spec.FileName} exists but its {expected.Name} does not match; downloading it again.");
        }

        var partial = destination + ".part";
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var actualHash = await DownloadOnceAsync(spec, partial, expected, progress, ct).ConfigureAwait(false);
                    if (expected is not null && !expected.Matches(actualHash))
                    {
                        throw new InvalidDataException(
                            $"The downloaded file {spec.FileName} is damaged or not the expected file: its {expected.Name} is {actualHash} " +
                            $"but the vendor's catalog says {expected.Hex}. It was deleted. Try again later, and if this keeps happening the vendor may have replaced the file.");
                    }

                    File.Move(partial, destination, overwrite: true);
                    _log.Info(expected is null
                        ? $"Downloaded {spec.FileName} (no hash was published to check it against)."
                        : $"Downloaded {spec.FileName}; {expected.Name} verified.");
                    return destination;
                }
                catch (Exception ex) when (attempt < MaxRetries && IsTransient(ex, ct))
                {
                    var delay = _backoff(attempt + 1);
                    _log.Warn($"Download of {spec.FileName} failed ({ex.Message}). Retrying in {delay.TotalSeconds:0} s (retry {attempt + 1} of {MaxRetries}).");
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                    if (_waitForNetwork is not null)
                    {
                        await _waitForNetwork(spec.Url.Host, ct).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (IsTransient(ex, ct))
                {
                    throw new IOException(
                        $"Could not download {spec.FileName} after {MaxRetries + 1} attempts: {ex.Message} Check your internet connection and try again.",
                        ex);
                }
            }
        }
        catch
        {
            // Every way out except success, cancellation included, removes the unverified bytes, so a
            // folder the user chose to save into never ends up holding a half-downloaded package.
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>Rejects names that could escape the destination folder.</summary>
    internal static void ValidateFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName.Contains('/', StringComparison.Ordinal)
            || fileName.Contains('\\', StringComparison.Ordinal)
            || fileName.Contains(':', StringComparison.Ordinal)
            || fileName.Contains("..", StringComparison.Ordinal)
            || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || Path.IsPathRooted(fileName))
        {
            throw new ArgumentException(
                $"The download file name '{fileName}' is not a plain file name (it contains a folder separator, \"..\" or an invalid character), so it was refused. This is a problem in the driver catalog entry.",
                nameof(fileName));
        }
    }

    /// <summary>Downloads to <paramref name="partial"/> and returns the lower-case hex hash of what was written (or empty when not checked).</summary>
    private async Task<string> DownloadOnceAsync(DownloadSpec spec, string partial, ExpectedHash? expected, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            stall.CancelAfter(_stallTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, SecureUrl(spec.Url));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(DescribeStatus(spec, response.StatusCode), null, response.StatusCode);
            }

            var limit = MaxBytes(spec.SizeBytes);
            if (response.Content.Headers.ContentLength is { } length && length > limit)
            {
                throw TooLarge(spec, length);
            }

            var total = response.Content.Headers.ContentLength ?? spec.SizeBytes;
            using var hash = expected?.CreateHash();
            var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
                await using (target.ConfigureAwait(false))
                {
                    var buffer = new byte[BufferSize];
                    long received = 0;
                    var sinceReport = Stopwatch.StartNew();
                    progress?.Report(new DownloadProgress(0, total));
                    while (true)
                    {
                        stall.CancelAfter(_stallTimeout);
                        var read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        hash?.AppendData(buffer, 0, read);
                        received += read;
                        if (received > limit)
                        {
                            throw TooLarge(spec, received);
                        }

                        if (sinceReport.Elapsed >= ProgressInterval)
                        {
                            progress?.Report(new DownloadProgress(received, total));
                            sinceReport.Restart();
                        }
                    }

                    progress?.Report(new DownloadProgress(received, total ?? received));
                    if (response.Content.Headers.ContentLength is { } announced && announced != received)
                    {
                        throw new IOException($"The connection closed early: received {received:N0} of {announced:N0} bytes.");
                    }
                }
            }

            return hash is null ? string.Empty : Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && stall.IsCancellationRequested)
        {
            throw new TimeoutException($"The download stalled: no data arrived for {_stallTimeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>
    /// The URL with http:// replaced by https://. Catalog URLs come from vendor data, and some sources pass any
    /// scheme through. Over plain HTTP, anyone on the network could swap the file for an older vendor-signed one
    /// when no hash is published. Every vendor host serves its files over HTTPS too. (HttpClient itself already
    /// refuses to follow a redirect from HTTPS to HTTP.)
    /// </summary>
    internal static Uri SecureUrl(Uri url) =>
        url.Scheme == Uri.UriSchemeHttp ? new UriBuilder(url) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri : url;

    /// <summary>
    /// The most bytes accepted for a download: the catalog size plus the same again (at least 64 MiB) as room
    /// for a catalog that lists a stale size, or 8 GiB when no size is listed. Without it a server that never
    /// ends its response, or announces a huge one, fills the disk before any hash can be checked.
    /// </summary>
    internal static long MaxBytes(long? catalogSize) =>
        catalogSize is > 0 and var size ? size + Math.Max(size, MinSizeSlack) : MaxUnknownSize;

    /// <summary>Not transient: retrying would only fetch the same oversized response again.</summary>
    private static InvalidDataException TooLarge(DownloadSpec spec, long bytes) => new(
        $"The server sent more data for {spec.FileName} than expected ({bytes:N0} bytes" +
        (spec.SizeBytes is > 0 ? $"; the vendor's catalog lists {spec.SizeBytes:N0}" : string.Empty) +
        "), so the download was stopped and deleted. Try again later.");

    private static string DescribeStatus(DownloadSpec spec, HttpStatusCode status)
    {
        var code = ((int)status).ToString(CultureInfo.InvariantCulture);
        return status switch
        {
            HttpStatusCode.NotFound or HttpStatusCode.Gone =>
                $"The download link for {spec.FileName} no longer works (HTTP {code}). The vendor may have moved the file; scan again to get a fresh link.",
            HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized =>
                $"The vendor's server refused the download of {spec.FileName} (HTTP {code}). Try again later, or download it from the vendor's website.",
            _ => $"The server returned HTTP {code} for {spec.FileName}.",
        };
    }

    /// <summary>Network hiccups, 5xx/408/429 responses, stalls and disk I/O errors are worth retrying; everything else is not.</summary>
    internal static bool IsTransient(Exception ex, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return false;
        }

        return ex switch
        {
            HttpRequestException { StatusCode: null } => true,
            HttpRequestException { StatusCode: { } status } => (int)status >= 500 || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests,
            TimeoutException => true,
            OperationCanceledException => true, // HttpClient.Timeout, not the caller's token.
            IOException io => !IsDiskFull(io),
            _ => false,
        };
    }

    private static bool IsDiskFull(IOException io) =>
        io.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: a leftover .part file is overwritten on the next attempt.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
    }
}

/// <summary>The strongest hash a <see cref="DownloadSpec"/> publishes: SHA-256, else SHA-1, else MD5.</summary>
internal sealed record ExpectedHash(string Name, HashAlgorithmName Algorithm, string Hex)
{
    public static ExpectedHash? From(DownloadSpec spec)
    {
        if (!string.IsNullOrWhiteSpace(spec.Sha256))
        {
            return new("SHA-256", HashAlgorithmName.SHA256, Normalize(spec.Sha256));
        }

        if (!string.IsNullOrWhiteSpace(spec.Sha1))
        {
            return new("SHA-1", HashAlgorithmName.SHA1, Normalize(spec.Sha1));
        }

        if (!string.IsNullOrWhiteSpace(spec.Md5))
        {
            return new("MD5", HashAlgorithmName.MD5, Normalize(spec.Md5));
        }

        return null;
    }

    public IncrementalHash CreateHash() => IncrementalHash.CreateHash(Algorithm);

    public bool Matches(string actualHex) => string.Equals(Hex, Normalize(actualHex), StringComparison.Ordinal);

    public async Task<bool> MatchesFileAsync(string path, CancellationToken ct)
    {
        using var hash = CreateHash();
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
            }
        }

        return Matches(Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static string Normalize(string hex) => hex.Trim().Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
}
