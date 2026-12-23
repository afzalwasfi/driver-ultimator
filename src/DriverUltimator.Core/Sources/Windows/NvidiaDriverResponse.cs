using System.Globalization;
using System.Text.Json;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>The newest driver NVIDIA's lookup service names for a GPU.</summary>
internal sealed record NvidiaDriver(string Version, string Name, DateOnly? ReleaseDate, Uri DownloadUrl, Uri? DetailsUrl, bool IsBeta);

/// <summary>Pure parser for NVIDIA's getDispDrvrByDevid JSON answer.</summary>
internal static class NvidiaDriverResponse
{
    /// <summary>
    /// Reads DriverAttributes. NVIDIA answers an unknown device with HTTP 404 and "DriverAttributes": [],
    /// which gives null here, as does any answer without a version or download link.
    /// </summary>
    public static NvidiaDriver? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("DriverAttributes", out var attrs) || attrs.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var version = String(attrs, "Version");
        var download = WindowsCatalogHelpers.TryUri(String(attrs, "DownloadURLAdmin")) ?? WindowsCatalogHelpers.TryUri(String(attrs, "DownloadURL"));
        if (string.IsNullOrWhiteSpace(version) || download is null)
        {
            return null;
        }

        var released = String(attrs, "ReleaseDateTime");
        return new NvidiaDriver(
            version.Trim(),
            String(attrs, "Name") ?? "NVIDIA graphics driver",
            released is { Length: >= 10 } ? WindowsCatalogHelpers.ParseDate(released[..10], "yyyy-MM-dd") : null,
            download,
            WindowsCatalogHelpers.TryUri(String(attrs, "DetailsURL")),
            Flag(attrs, "IsBeta"));
    }

    private static string? String(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    /// <summary>NVIDIA sends flags as numbers (0/1); strings and booleans are accepted too.</summary>
    private static bool Flag(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v))
        {
            return false;
        }

        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => v.TryGetInt32(out var n) && n != 0,
            JsonValueKind.String => v.GetString() is { } s && (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                                                               (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i != 0)),
            _ => false,
        };
    }
}
