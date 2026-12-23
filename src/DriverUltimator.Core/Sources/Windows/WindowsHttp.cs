using System.Net.Http.Headers;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>
/// Builds HTTP requests for vendor catalogs. Some vendor servers refuse requests with no
/// User-Agent, so one is added per request when the shared client has none (the shared
/// client's defaults are never changed).
/// </summary>
internal static class WindowsHttp
{
    private static readonly ProductInfoHeaderValue Agent = new("DriverUltimator", "1.0");

    public static HttpRequestMessage Get(HttpClient http, Uri url) => Create(http, HttpMethod.Get, url);

    public static HttpRequestMessage Create(HttpClient http, HttpMethod method, Uri url)
    {
        var request = new HttpRequestMessage(method, url);
        if (http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            request.Headers.UserAgent.Add(Agent);
        }

        return request;
    }

    /// <summary>GETs a URL as text. Throws <see cref="HttpRequestException"/> with a readable message on failure.</summary>
    public static async Task<string> GetStringAsync(HttpClient http, Uri url, CancellationToken ct)
    {
        using var request = Get(http, url);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Could not read {url.GetLeftPart(UriPartial.Path)}: the server answered {(int)response.StatusCode} {response.ReasonPhrase}.",
                null,
                response.StatusCode);
        }

        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The last path segment of a URL, safe to use as a file name.</summary>
    public static string FileNameOf(Uri url)
    {
        var name = Uri.UnescapeDataString(url.Segments.Length > 0 ? url.Segments[^1] : string.Empty).Trim('/');
        foreach (var bad in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(bad, '_');
        }

        return string.IsNullOrWhiteSpace(name) ? "download.bin" : name;
    }
}
