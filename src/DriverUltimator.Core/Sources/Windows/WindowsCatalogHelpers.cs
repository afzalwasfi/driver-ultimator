using System.Globalization;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Core.Sources.Windows;

/// <summary>Small shared helpers for the Windows vendor sources.</summary>
internal static class WindowsCatalogHelpers
{
    /// <summary>First Windows 11 build. Windows 11 still reports version 10.0, so the build decides.</summary>
    public const int FirstWindows11Build = 22000;

    public static bool IsWindows11(SystemInfo system) => system.WindowsBuild is >= FirstWindows11Build;

    /// <summary>Normalised device class comparison ("Display", "Net", ...).</summary>
    public static bool IsClass(DeviceInfo device, string deviceClass) =>
        string.Equals(device.DeviceClass, deviceClass, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the device has no proper driver yet.</summary>
    public static bool NeedsDriver(DeviceInfo device) =>
        device.State != DeviceState.Ok || device.UsesGenericDriver || device.DriverVersion is null;

    /// <summary>"BIOS" and anything mentioning firmware is shown but never pre-selected.</summary>
    public static bool LooksLikeFirmware(string? category) =>
        category is not null &&
        (category.Contains("BIOS", StringComparison.OrdinalIgnoreCase) || category.Contains("Firmware", StringComparison.OrdinalIgnoreCase));

    public static DateOnly? ParseDate(string? text, params string[] formats)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateOnly.TryParseExact(text.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date
            : null;
    }

    /// <summary>
    /// Keeps the newest offer per device (by comparable version, then release date), separately for drivers
    /// and firmware so a firmware version never hides a driver for the same device or the other way round.
    /// </summary>
    public static IReadOnlyList<DriverOffer> NewestPerDevice(IEnumerable<DriverOffer> offers) =>
        offers
            .GroupBy(o => (Device: (o.DeviceInstanceId ?? string.Empty).ToUpperInvariant(), o.IsFirmware))
            .Select(g => g
                .OrderByDescending(o => DriverVersion.ParseOrNull(o.EffectiveVersion), Comparer<DriverVersion?>.Create(CompareVersions))
                .ThenByDescending(o => o.ReleaseDate)
                .First())
            .ToList();

    public static int CompareVersions(DriverVersion? a, DriverVersion? b) => (a, b) switch
    {
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        _ => a.CompareTo(b),
    };

    public static Uri? TryUri(string? text) =>
        !string.IsNullOrWhiteSpace(text) && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) ? uri : null;
}
