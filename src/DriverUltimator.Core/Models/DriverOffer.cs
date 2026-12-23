namespace DriverUltimator.Core.Models;

public enum InstallMethod
{
    /// <summary>Run a vendor .exe with silent arguments from <see cref="InstallSpec.Arguments"/>.</summary>
    SilentExe,

    /// <summary>HP SoftPaq: extract with "-e -s -f &lt;dir&gt;", then run the SilentInstall command from the catalog.</summary>
    HpSoftPaq,

    /// <summary>Dell Update Package: run with "/s" (and "/l=&lt;log&gt;").</summary>
    DellUpdatePackage,

    /// <summary>Lenovo package: run ExtractCommand, then the Install Cmdline. Both in <see cref="InstallSpec"/>.</summary>
    LenovoPackage,

    /// <summary>NVIDIA display driver package: run with "-s -noreboot -noeula".</summary>
    NvidiaSetup,

    /// <summary>A .cab of INF drivers (Microsoft Update Catalog): extract, then "pnputil /add-driver *.inf /subdirs /install".</summary>
    InfCab,

    /// <summary>Linux: run <see cref="InstallSpec.Command"/> through pkexec.</summary>
    LinuxCommand,

    /// <summary>No automatic install: open <see cref="InstallSpec.Url"/> (the vendor's own official tool or page).</summary>
    OpenUrl,
}

public sealed record DownloadSpec
{
    public required Uri Url { get; init; }

    /// <summary>File name to save as. Must not contain path separators.</summary>
    public required string FileName { get; init; }

    /// <summary>Expected SHA-256, hex. Verified when present.</summary>
    public string? Sha256 { get; init; }

    /// <summary>Expected SHA-1, hex. Verified when present and no SHA-256 is given.</summary>
    public string? Sha1 { get; init; }

    /// <summary>Expected MD5, hex. Verified only when no stronger hash is given.</summary>
    public string? Md5 { get; init; }

    public long? SizeBytes { get; init; }

    /// <summary>
    /// When set, the Authenticode signer subject must contain this text (case-insensitive),
    /// e.g. "NVIDIA Corporation", "HP Inc.", "Dell", "Lenovo", "Microsoft". Windows only.
    /// </summary>
    public string? ExpectedSigner { get; init; }
}

public sealed record InstallSpec
{
    public required InstallMethod Method { get; init; }

    /// <summary>Arguments for the installer, or the HP SilentInstall / Lenovo Install command line.</summary>
    public string? Arguments { get; init; }

    /// <summary>Lenovo ExtractCommand (with %PACKAGEPATH% placeholder), when needed.</summary>
    public string? ExtractCommand { get; init; }

    /// <summary>Linux: argv to run as root, e.g. ["fwupdmgr", "update", "-y", "&lt;device-id&gt;"].</summary>
    public IReadOnlyList<string> Command { get; init; } = [];

    /// <summary>For <see cref="InstallMethod.OpenUrl"/>.</summary>
    public Uri? Url { get; init; }

    /// <summary>Exit codes that mean success. 0 is always success.</summary>
    public IReadOnlyList<int> SuccessExitCodes { get; init; } = [0];

    /// <summary>Exit codes that mean success but a restart is needed (e.g. 3010, 2 for Dell DUP).</summary>
    public IReadOnlyList<int> RebootExitCodes { get; init; } = [3010];
}

/// <summary>A driver one source can provide for one device (or a standalone update such as firmware).</summary>
public sealed record DriverOffer
{
    /// <summary>Stable source ID, e.g. "hp", "dell", "lenovo", "nvidia", "mucatalog", "fwupd".</summary>
    public required string SourceId { get; init; }

    /// <summary>Shown to the user, e.g. "HP official catalog".</summary>
    public required string SourceName { get; init; }

    /// <summary>Package title, e.g. "Intel Video Driver and Control Panel".</summary>
    public required string Title { get; init; }

    /// <summary>Version as the vendor shows it, e.g. "31.0.101.2130" or "621.47".</summary>
    public required string Version { get; init; }

    /// <summary>
    /// Version in the same scheme as <see cref="DeviceInfo.DriverVersion"/>, used to compare with
    /// the installed driver and with other sources. Defaults to <see cref="Version"/>.
    /// </summary>
    public string? ComparableVersion { get; init; }

    /// <summary>
    /// Set by the source when it already compared against the installed driver itself
    /// (e.g. NVIDIA, whose public version uses a different scheme). Null lets the engine decide.
    /// </summary>
    public bool? NewerThanInstalled { get; init; }

    public DateOnly? ReleaseDate { get; init; }

    /// <summary>
    /// Date of the driver this offer installs (the INF DriverVer date), when the source knows it.
    /// Windows ranks equally matching drivers by this date before their version, so an offer whose
    /// driver is older than the installed one would be installed but never used.
    /// </summary>
    public DateOnly? DriverDate { get; init; }

    /// <summary>The <see cref="DeviceInfo.InstanceId"/> this offer is for, or null for a standalone update.</summary>
    public string? DeviceInstanceId { get; init; }

    /// <summary>Category, e.g. "Graphics", "Network", "Audio", "Chipset", "Firmware", "BIOS".</summary>
    public string Category { get; init; } = "Driver";

    public string? Description { get; init; }

    public DownloadSpec? Download { get; init; }

    public required InstallSpec Install { get; init; }

    public Uri? DetailsUrl { get; init; }

    public bool MayRequireReboot { get; init; } = true;

    /// <summary>BIOS and firmware updates are shown but never pre-selected.</summary>
    public bool IsFirmware { get; init; }

    public string EffectiveVersion => ComparableVersion ?? Version;
}
