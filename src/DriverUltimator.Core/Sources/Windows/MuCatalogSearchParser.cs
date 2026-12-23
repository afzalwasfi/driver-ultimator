using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>One result row of a Microsoft Update Catalog search.</summary>
/// <param name="UpdateId">The update GUID (the row id without its "_R&lt;n&gt;" suffix).</param>
/// <param name="Title">C1, e.g. "Intel Corporation Display Driver Update (31.0.101.2145)".</param>
/// <param name="Products">C2, e.g. "Windows 10, version 1903 and later, Servicing Drivers".</param>
/// <param name="Classification">C3, e.g. "Drivers (Video)".</param>
/// <param name="LastUpdated">C4 (M/d/yyyy).</param>
/// <param name="Version">C5, or the version in the title when C5 reads "n/a".</param>
/// <param name="SizeBytes">C6 exact byte count.</param>
internal sealed record MuCatalogRow(
    string UpdateId,
    string Title,
    string Products,
    string Classification,
    DateOnly? LastUpdated,
    string? Version,
    long? SizeBytes);

/// <summary>Pure parser for https://catalog.update.microsoft.com/Search.aspx result pages.</summary>
internal static partial class MuCatalogSearchParser
{
    public static IReadOnlyList<MuCatalogRow> Parse(string html)
    {
        var rows = new List<MuCatalogRow>();
        foreach (Match row in RowRegex().Matches(html))
        {
            var guid = row.Groups["guid"].Value;
            var cells = new Dictionary<int, string>();
            foreach (Match cell in CellRegex().Matches(row.Value))
            {
                if (string.Equals(cell.Groups["guid"].Value, guid, StringComparison.OrdinalIgnoreCase))
                {
                    cells[int.Parse(cell.Groups["col"].Value, CultureInfo.InvariantCulture)] = cell.Groups["body"].Value;
                }
            }

            var title = CleanText(cells.GetValueOrDefault(1));
            if (title.Length == 0)
            {
                continue;
            }

            var versionCell = CleanText(cells.GetValueOrDefault(5));
            var version = Versioning.DriverVersion.TryParse(versionCell, out _) ? versionCell : VersionFromTitle(title);
            var sizeMatch = OriginalSizeRegex().Match(cells.GetValueOrDefault(6) ?? string.Empty);

            rows.Add(new MuCatalogRow(
                guid,
                title,
                CleanText(cells.GetValueOrDefault(2)),
                CleanText(cells.GetValueOrDefault(3)),
                WindowsCatalogHelpers.ParseDate(CleanText(cells.GetValueOrDefault(4)), "M/d/yyyy"),
                version,
                sizeMatch.Success && long.TryParse(sizeMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null));
        }

        return rows;
    }

    /// <summary>
    /// The catalog's error number ("8DDD0010") when it answered with its error page instead of results. That page
    /// comes with HTTP 200 and has no result rows, so without this check it reads like "nothing found". It is what
    /// the catalog serves when it is overloaded, and for searches its request filter rejects, such as text with
    /// "&lt;" or "&amp;#" in it.
    /// </summary>
    public static string? ErrorNumber(string html)
    {
        if (!html.Contains("id=\"errorPageDisplayedError\"", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var m = ErrorNumberRegex().Match(html);
        return m.Success ? m.Groups[1].Value : "unknown";
    }

    /// <summary>How many result pages there are: 40 for "1 - 25 of 1000 (page 1 of 40)"; 1 when the page does not say.</summary>
    public static int PageCount(string html)
    {
        var m = PageCountRegex().Match(html);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pages) && pages > 0 ? pages : 1;
    }

    /// <summary>
    /// The version written in a title: "Intel Corporation - Display - 31.0.101.2121" or
    /// "Realtek Driver Update (10.79.50.1003)". The last dotted number wins.
    /// </summary>
    public static string? VersionFromTitle(string title)
    {
        var matches = TitleVersionRegex().Matches(title);
        return matches.Count == 0 ? null : matches[^1].Value;
    }

    /// <summary>Strips tags, decodes entities (&amp;amp;) and collapses runs of whitespace.</summary>
    public static string CleanText(string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return string.Empty;
        }

        var text = WebUtility.HtmlDecode(TagRegex().Replace(html, " "));
        return SpaceRegex().Replace(text, " ").Trim();
    }

    [GeneratedRegex("""<tr\s+id="(?<guid>[0-9a-fA-F-]{36})_R\d+"[\s\S]*?</tr>""")]
    private static partial Regex RowRegex();

    [GeneratedRegex("""<td[^>]*\bid="(?<guid>[0-9a-fA-F-]{36})_C(?<col>\d+)_R\d+"[^>]*>(?<body>[\s\S]*?)</td>""")]
    private static partial Regex CellRegex();

    [GeneratedRegex("""_originalSize"[^>]*>\s*(\d+)\s*<""")]
    private static partial Regex OriginalSizeRegex();

    [GeneratedRegex(@"\d+(?:\.\d+){1,3}")]
    private static partial Regex TitleVersionRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"Error number:\s*(?:</span>)?\s*([0-9A-Fa-f]{8})")]
    private static partial Regex ErrorNumberRegex();

    [GeneratedRegex(@"\(page \d+ of (\d+)\)")]
    private static partial Regex PageCountRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
