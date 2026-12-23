using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DriverUltimator.Core.Sources.Linux;

/// <summary>One firmware update from fwupd: the device and its newest release.</summary>
internal sealed record FwupdUpdate(
    string DeviceName,
    string DeviceId,
    string? DeviceVendor,
    string? InstalledVersion,
    string Version,
    string? Summary,
    string? Description,
    DateOnly? ReleaseDate,
    Uri? Homepage);

/// <summary>
/// Parses <c>fwupdmgr get-updates --json</c>: {"Devices":[{"Name","DeviceId","Version","Vendor",
/// "Releases":[{"Version","Summary","Description","Created",...}]}]}. Key names follow
/// libfwupd's FWUPD_RESULT_KEY_* constants. "Nothing to do" errors give an empty list.
/// </summary>
internal static partial class FwupdParser
{
    /// <summary>FWUPD_ERROR_NOTHING_TO_DO.</summary>
    private const int NothingToDoCode = 9;

    public static IReadOnlyList<FwupdUpdate> Parse(string? output)
    {
        var json = ExtractJson(output);
        if (json is null)
        {
            if (IsNothingToDoText(output))
            {
                return [];
            }

            throw new InvalidDataException("fwupd returned no JSON. " + FirstLine(output));
        }

        using var doc = ParseJson(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("fwupd returned JSON in an unexpected shape.");
        }

        if (root.TryGetProperty("Error", out var error) && !root.TryGetProperty("Devices", out _))
        {
            var message = Str(error, "Message") ?? "unknown error";
            var code = error.TryGetProperty("Code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n) ? n : -1;
            if (code == NothingToDoCode || IsNothingToDoText(message))
            {
                return [];
            }

            throw new InvalidOperationException($"fwupd reported an error: {message}");
        }

        if (!root.TryGetProperty("Devices", out var devices) || devices.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var updates = new List<FwupdUpdate>();
        foreach (var device in devices.EnumerateArray())
        {
            var deviceId = Str(device, "DeviceId");
            if (deviceId is null || !device.TryGetProperty("Releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            // fwupd lists the newest release first.
            var release = releases.EnumerateArray().FirstOrDefault(r => Str(r, "Version") is not null);
            if (release.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            updates.Add(new FwupdUpdate(
                DeviceName: Str(device, "Name") ?? "Device firmware",
                DeviceId: deviceId,
                DeviceVendor: Str(device, "Vendor"),
                InstalledVersion: Str(device, "Version"),
                Version: Str(release, "Version")!,
                Summary: Str(release, "Summary"),
                Description: StripMarkup(Str(release, "Description")),
                ReleaseDate: Created(release),
                Homepage: Uri.TryCreate(Str(release, "Homepage"), UriKind.Absolute, out var home) && home.Scheme == Uri.UriSchemeHttps ? home : null));
        }

        return updates;
    }

    /// <summary>True when fwupd says there is nothing to update.</summary>
    public static bool IsNothingToDoText(string? text) =>
        !string.IsNullOrEmpty(text)
        && (text.Contains("No updatable devices", StringComparison.OrdinalIgnoreCase)
            || text.Contains("No updates available", StringComparison.OrdinalIgnoreCase)
            || text.Contains("No upgrades for", StringComparison.OrdinalIgnoreCase)
            || text.Contains("No devices", StringComparison.OrdinalIgnoreCase));

    /// <summary>Turns fwupd's AppStream markup ("&lt;p&gt;..&lt;/p&gt;&lt;ul&gt;&lt;li&gt;..") into plain text.</summary>
    internal static string? StripMarkup(string? markup)
    {
        if (string.IsNullOrWhiteSpace(markup))
        {
            return null;
        }

        var text = ListItemRegex().Replace(markup, "\n- ");
        text = BlockEndRegex().Replace(text, "\n");
        text = TagRegex().Replace(text, string.Empty);
        text = WebUtility.HtmlDecode(text);
        var lines = text.Split('\n').Select(l => WhitespaceRegex().Replace(l, " ").Trim()).Where(l => l.Length > 0);
        var joined = string.Join('\n', lines);
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>Plain text may come before the JSON (seen with some fwupd versions), so start at the first line opening an object.</summary>
    private static string? ExtractJson(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var trimmed = output.TrimStart();
        if (trimmed.StartsWith('{'))
        {
            return trimmed;
        }

        var m = JsonStartRegex().Match(output);
        return m.Success ? output[m.Index..] : null;
    }

    /// <summary>Cut-off output (fwupdmgr killed or crashed) reads as bad data, not as a raw JSON parser error.</summary>
    private static JsonDocument ParseJson(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("fwupd returned JSON that could not be read: " + ex.Message, ex);
        }
    }

    private static DateOnly? Created(JsonElement release)
    {
        if (release.TryGetProperty("Created", out var created) && created.ValueKind == JsonValueKind.Number && created.TryGetInt64(out var seconds) && seconds > 0)
        {
            return DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime);
        }

        return null;
    }

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;

    private static string FirstLine(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "The output was empty." : text.Trim().Split('\n')[0].Trim();

    [GeneratedRegex(@"^\{", RegexOptions.Multiline)]
    private static partial Regex JsonStartRegex();

    [GeneratedRegex(@"<li>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItemRegex();

    [GeneratedRegex(@"</(p|li|ul|ol)>|<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEndRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
