using System.Text.RegularExpressions;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>The file behind a catalog update, as listed by DownloadDialog.aspx.</summary>
/// <param name="Url">Direct download URL of the .cab.</param>
/// <param name="FileName">Suggested file name.</param>
/// <param name="Sha1">SHA-1 in hex (the page gives it as base64 "digest").</param>
/// <param name="Sha256">SHA-256 in hex (the page gives it as base64 "sha256"), when present.</param>
internal sealed record MuCatalogDownload(Uri Url, string FileName, string? Sha1, string? Sha256);

/// <summary>Pure parser for https://catalog.update.microsoft.com/DownloadDialog.aspx responses.</summary>
internal static partial class MuCatalogDownloadDialog
{
    /// <summary>Form body for one update, exactly as the catalog web page posts it.</summary>
    public static string UpdateIdsJson(string updateId) =>
        $$"""[{"size":0,"languages":"","uidInfo":"{{updateId}}","updateID":"{{updateId}}"}]""";

    /// <summary>Reads the first file of the first update, or null when the page lists none.</summary>
    public static MuCatalogDownload? Parse(string html)
    {
        var url = Field(html, "url");
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            return null;
        }

        // The catalog still hands out some http:// links; the same host serves them over HTTPS.
        if (uri.Scheme == "http")
        {
            uri = new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri;
        }

        var fileName = Field(html, "fileName");
        return new MuCatalogDownload(
            uri,
            string.IsNullOrWhiteSpace(fileName) ? WindowsHttp.FileNameOf(uri) : WindowsHttp.SafeFileName(fileName),
            Base64ToHex(Field(html, "digest")),
            Base64ToHex(Field(html, "sha256")));
    }

    internal static string? Base64ToHex(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        try
        {
            return Convert.ToHexString(Convert.FromBase64String(base64.Trim()));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? Field(string html, string name)
    {
        foreach (Match m in FieldRegex().Matches(html))
        {
            if (string.Equals(m.Groups["name"].Value, name, StringComparison.Ordinal))
            {
                return m.Groups["value"].Value;
            }
        }

        return null;
    }

    [GeneratedRegex(@"downloadInformation\[0\]\.files\[0\]\.(?<name>\w+)\s*=\s*'(?<value>[^']*)'")]
    private static partial Regex FieldRegex();
}
