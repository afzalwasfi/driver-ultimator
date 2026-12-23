using System.Globalization;
using System.Runtime.InteropServices;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>Raw values read from WMI and the registry, before any clean-up.</summary>
internal sealed record WindowsSystemFacts(
    string? Manufacturer,
    string? Model,
    string? SystemSku,
    string? BaseboardProduct,
    string? OsCaption,
    string? OsVersion,
    string? BuildNumber,
    string? DisplayVersion,
    string? ReleaseId,
    Architecture Architecture);

/// <summary>Turns <see cref="WindowsSystemFacts"/> into a <see cref="SystemInfo"/>. Pure, so it is unit-tested.</summary>
internal static class SystemInfoMapper
{
    public static SystemInfo Map(WindowsSystemFacts facts)
    {
        var manufacturer = Clean(facts.Manufacturer);
        var model = Clean(facts.Model);
        var osVersion = Clean(facts.OsVersion) ?? Environment.OSVersion.Version.ToString();
        return new SystemInfo
        {
            Os = OsFamily.Windows,
            OsName = OsName(facts.OsCaption),
            OsVersion = osVersion,
            WindowsBuild = int.TryParse(Clean(facts.BuildNumber), NumberStyles.Integer, CultureInfo.InvariantCulture, out var build) ? build : null,
            WindowsDisplayVersion = Clean(facts.DisplayVersion) ?? Clean(facts.ReleaseId),
            Architecture = ArchitectureName(facts.Architecture),
            Manufacturer = manufacturer,
            Model = model,
            SystemSku = Clean(facts.SystemSku),
            BaseboardProduct = Clean(facts.BaseboardProduct),
            LenovoMachineType = LenovoMachineType(manufacturer, model),
        };
    }

    /// <summary>"x64", "arm64" or "x86"; other architectures fall back to their lower-case name.</summary>
    public static string ArchitectureName(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => architecture.ToString().ToLowerInvariant(),
    };

    /// <summary>"Microsoft Windows 10 Pro" becomes "Windows 10 Pro".</summary>
    public static string OsName(string? caption)
    {
        var name = Clean(caption);
        if (name is null)
        {
            return "Windows";
        }

        const string prefix = "Microsoft ";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? name[prefix.Length..].Trim() : name;
    }

    /// <summary>The first 4 characters of the model ("20QDCTO1WW" gives "20QD") on Lenovo machines; otherwise null.</summary>
    public static string? LenovoMachineType(string? manufacturer, string? model) =>
        string.Equals(manufacturer, "LENOVO", StringComparison.OrdinalIgnoreCase) && model is { Length: >= 4 }
            ? model[..4].ToUpperInvariant()
            : null;

    /// <summary>Trims, and turns empty values and common SMBIOS placeholders into null.</summary>
    public static string? Clean(string? value)
    {
        var trimmed = value?.Trim().TrimEnd('\0').Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Default string", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("System Product Name", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("None", StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }
}
