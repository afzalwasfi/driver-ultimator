namespace DriverUltimator.Core.Models;

public enum OsFamily
{
    Windows,
    Linux,
}

/// <summary>
/// What we know about the machine. Driver sources use this to decide whether they apply
/// (for example the HP catalog only runs on HP hardware) and to pick the right catalog.
/// </summary>
public sealed record SystemInfo
{
    public required OsFamily Os { get; init; }

    /// <summary>Human-readable OS name, e.g. "Windows 10 Pro" or "Ubuntu 24.04.1 LTS".</summary>
    public required string OsName { get; init; }

    /// <summary>OS version, e.g. "10.0.19045" on Windows or the kernel release on Linux.</summary>
    public required string OsVersion { get; init; }

    /// <summary>Windows build number, e.g. 19045 or 22631. Null on Linux.</summary>
    public int? WindowsBuild { get; init; }

    /// <summary>Windows feature-update name, e.g. "22H2" or "24H2". Null on Linux.</summary>
    public string? WindowsDisplayVersion { get; init; }

    /// <summary>"x64", "arm64" or "x86".</summary>
    public required string Architecture { get; init; }

    /// <summary>System manufacturer from SMBIOS, e.g. "HP", "Dell Inc.", "LENOVO".</summary>
    public string? Manufacturer { get; init; }

    /// <summary>Marketing model name, e.g. "HP EliteBook 840 G5".</summary>
    public string? Model { get; init; }

    /// <summary>SMBIOS system SKU. Dell catalogs key on this (e.g. "0816").</summary>
    public string? SystemSku { get; init; }

    /// <summary>Baseboard product. HP catalogs key on this (e.g. "83B2").</summary>
    public string? BaseboardProduct { get; init; }

    /// <summary>Lenovo machine type: the first 4 characters of the model, e.g. "20QD".</summary>
    public string? LenovoMachineType { get; init; }

    /// <summary>Linux distribution ID from /etc/os-release, e.g. "ubuntu", "fedora", "arch".</summary>
    public string? LinuxDistroId { get; init; }

    /// <summary>Linux ID_LIKE values from /etc/os-release, e.g. ["debian"].</summary>
    public IReadOnlyList<string> LinuxDistroLike { get; init; } = [];

    /// <summary>Linux distribution version from /etc/os-release, e.g. "24.04".</summary>
    public string? LinuxDistroVersion { get; init; }
}
