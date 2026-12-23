using System.Runtime.InteropServices;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// Reads distribution details from /etc/os-release, the kernel release from /proc and the
/// machine's make and model from /sys/class/dmi/id.
/// </summary>
public sealed class LinuxSystemInfoProvider : ISystemInfoProvider
{
    private readonly IProcessRunner _runner;
    private readonly ILinuxFileSystem _fs;

    /// <param name="runner">Runs <c>uname -r</c> when /proc is unavailable.</param>
    /// <param name="rootPath">Root of the file tree to read; "/" on a real system.</param>
    public LinuxSystemInfoProvider(IProcessRunner runner, string rootPath = "/")
        : this(runner, new RootedFileSystem(rootPath))
    {
    }

    internal LinuxSystemInfoProvider(IProcessRunner runner, ILinuxFileSystem fs)
    {
        _runner = runner;
        _fs = fs;
    }

    public async Task<SystemInfo> GetAsync(CancellationToken ct)
    {
        var osRelease = OsReleaseParser.Parse(_fs.ReadAllText("/etc/os-release") ?? _fs.ReadAllText("/usr/lib/os-release"));
        var kernel = await KernelRelease.GetAsync(_fs, _runner, ct).ConfigureAwait(false);

        var vendor = Dmi("sys_vendor");
        var product = Dmi("product_name");
        var productVersion = Dmi("product_version");
        var isLenovo = string.Equals(vendor, "LENOVO", StringComparison.OrdinalIgnoreCase);

        return new SystemInfo
        {
            Os = OsFamily.Linux,
            OsName = osRelease.GetValueOrDefault("PRETTY_NAME")
                ?? JoinNonEmpty(osRelease.GetValueOrDefault("NAME"), osRelease.GetValueOrDefault("VERSION"))
                ?? "Linux",
            OsVersion = kernel ?? "unknown",
            Architecture = ArchitectureName(RuntimeInformation.OSArchitecture),
            Manufacturer = vendor,

            // Lenovo puts the machine type (e.g. "20QDCTO1WW") in product_name and the marketing name in product_version.
            Model = isLenovo && productVersion is not null ? productVersion : product,
            LenovoMachineType = isLenovo && product is { Length: >= 4 } ? product[..4].ToUpperInvariant() : null,
            SystemSku = Dmi("product_sku"),
            BaseboardProduct = Dmi("board_name"),
            LinuxDistroId = osRelease.GetValueOrDefault("ID"),
            LinuxDistroLike = OsReleaseParser.SplitList(osRelease.GetValueOrDefault("ID_LIKE")),
            LinuxDistroVersion = osRelease.GetValueOrDefault("VERSION_ID"),
        };
    }

    internal static string ArchitectureName(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "x86",
        Architecture.Arm64 => "arm64",
        _ => architecture.ToString().ToLowerInvariant(),
    };

    private string? Dmi(string name)
    {
        var value = _fs.ReadAllText("/sys/class/dmi/id/" + name)?.Trim();
        return string.IsNullOrEmpty(value) || IsPlaceholder(value) ? null : value;
    }

    /// <summary>Firmware filler such as "To Be Filled By O.E.M." or "Default string" carries no information.</summary>
    private static bool IsPlaceholder(string value) =>
        value.Equals("To Be Filled By O.E.M.", StringComparison.OrdinalIgnoreCase)
        || value.Equals("Default string", StringComparison.OrdinalIgnoreCase)
        || value.Equals("System Product Name", StringComparison.OrdinalIgnoreCase)
        || value.Equals("Not Applicable", StringComparison.OrdinalIgnoreCase);

    private static string? JoinNonEmpty(string? a, string? b)
    {
        var joined = string.Join(' ', new[] { a, b }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return joined.Length == 0 ? null : joined;
    }
}

/// <summary>Reads the running kernel's release, e.g. "6.8.0-49-generic".</summary>
internal static class KernelRelease
{
    public static async Task<string?> GetAsync(ILinuxFileSystem fs, IProcessRunner runner, CancellationToken ct)
    {
        var fromProc = fs.ReadAllText("/proc/sys/kernel/osrelease")?.Trim();
        if (!string.IsNullOrEmpty(fromProc))
        {
            return fromProc;
        }

        var uname = await runner.TryRunAsync("uname", ["-r"], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        var text = uname is { ExitCode: 0 } ? uname.StandardOutput.Trim() : null;
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
