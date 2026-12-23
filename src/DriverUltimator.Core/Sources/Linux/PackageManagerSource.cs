using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Core.Sources.Linux;

/// <summary>The package managers this source understands.</summary>
public enum LinuxPackageManager
{
    Apt,
    Dnf,
    Zypper,
    Pacman,
}

/// <summary>
/// Pending updates for driver-related distribution packages (firmware, kernel, microcode, Mesa,
/// NVIDIA, Bluetooth). Uses the package lists already on disk: it never refreshes them.
/// </summary>
public sealed class PackageManagerSource : IDriverSource
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    private readonly IProcessRunner _runner;
    private readonly IAppLog _log;
    private readonly ToolLocator _tools;

    /// <param name="runner">Runs the package manager's list command.</param>
    /// <param name="log">Receives a summary of what was found.</param>
    /// <param name="rootPath">Root of the file tree in which to look for the package manager; "/" on a real system.</param>
    public PackageManagerSource(IProcessRunner runner, IAppLog log, string rootPath = "/")
        : this(runner, log, ToolLocator.ForRoot(new RootedFileSystem(rootPath)))
    {
    }

    internal PackageManagerSource(IProcessRunner runner, IAppLog log, ToolLocator tools)
    {
        _runner = runner;
        _log = log;
        _tools = tools;
    }

    public string Id => "packages";

    public string DisplayName => "System driver packages";

    /// <summary>The package manager found on this system, or null when none is supported.</summary>
    public LinuxPackageManager? Detect() =>
        _tools.Exists("apt") && _tools.Exists("apt-get") ? LinuxPackageManager.Apt
        : _tools.Exists("dnf") ? LinuxPackageManager.Dnf
        : _tools.Exists("zypper") ? LinuxPackageManager.Zypper
        : _tools.Exists("pacman") ? LinuxPackageManager.Pacman
        : null;

    public bool IsSupported(SystemInfo system) => system.Os == OsFamily.Linux && Detect() is not null;

    public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
    {
        var manager = Detect();
        if (manager is null)
        {
            return [];
        }

        status?.Report("Checking system packages for driver updates");
        var upgradable = await ListUpgradableAsync(manager.Value, ct).ConfigureAwait(false);
        var drivers = upgradable.Where(p => DriverPackageMatcher.IsDriverPackage(p.Name)).ToList();
        _log.Info($"packages: {upgradable.Count} upgradable, {drivers.Count} driver-related ({manager})");

        if (manager == LinuxPackageManager.Pacman)
        {
            return drivers.Count == 0 ? [] : [ArchFullUpdateOffer(drivers)];
        }

        return [.. drivers.Select(p => PackageOffer(manager.Value, p))];
    }

    internal DriverOffer PackageOffer(LinuxPackageManager manager, UpgradablePackage package)
    {
        var category = DriverPackageMatcher.Classify(package.Name) ?? "Driver";
        IReadOnlyList<string> command = manager switch
        {
            LinuxPackageManager.Apt => ["apt-get", "install", "--only-upgrade", "-y", package.Name],
            LinuxPackageManager.Dnf => ["dnf", "upgrade", "-y", package.Name],
            LinuxPackageManager.Zypper => ["zypper", "--non-interactive", "update", package.Name],
            _ => throw new ArgumentOutOfRangeException(nameof(manager), manager, "Arch Linux packages are offered as one full system update."),
        };

        var from = package.OldVersion is null ? string.Empty : $" from {package.OldVersion}";
        return new DriverOffer
        {
            SourceId = Id,
            SourceName = DisplayName,
            Title = package.Name,
            Version = package.NewVersion,
            NewerThanInstalled = true,
            Category = category,
            Description = $"Updates the {package.Name} package{from} to {package.NewVersion} from your distribution's repositories.",
            Install = new InstallSpec { Method = InstallMethod.LinuxCommand, Command = command },
            MayRequireReboot = category == DriverPackageMatcher.KernelCategory || DriverPackageMatcher.IsMicrocodePackage(package.Name),
        };
    }

    internal DriverOffer ArchFullUpdateOffer(IReadOnlyList<UpgradablePackage> drivers)
    {
        var list = string.Join(", ", drivers.Select(p => $"{p.Name} {p.NewVersion}"));
        var includesKernel = drivers.Any(p => DriverPackageMatcher.IsKernelPackage(p.Name));
        return new DriverOffer
        {
            SourceId = Id,
            SourceName = DisplayName,
            Title = "Full system update",
            Version = drivers.FirstOrDefault(p => DriverPackageMatcher.IsKernelPackage(p.Name))?.NewVersion ?? drivers[0].NewVersion,
            NewerThanInstalled = true,
            // A kernel in the batch means the installer must ask for a restart.
            Category = includesKernel ? DriverPackageMatcher.KernelCategory : "System",
            Description = "Arch Linux does not support updating only some packages (a partial upgrade can leave the system unable to start), "
                + "so this runs a full system update with pacman -Syu. It includes these driver packages: " + list + ".",
            Install = new InstallSpec { Method = InstallMethod.LinuxCommand, Command = ["pacman", "-Syu", "--noconfirm"] },
            MayRequireReboot = includesKernel || drivers.Any(p => DriverPackageMatcher.IsMicrocodePackage(p.Name)),
        };
    }

    private async Task<IReadOnlyList<UpgradablePackage>> ListUpgradableAsync(LinuxPackageManager manager, CancellationToken ct)
    {
        switch (manager)
        {
            case LinuxPackageManager.Apt:
            {
                var r = await RunAsync("apt", ["list", "--upgradable"], ct).ConfigureAwait(false);
                return r.ExitCode == 0 ? UpgradableListParsers.ParseApt(r.StandardOutput) : throw Failed("apt", r);
            }

            case LinuxPackageManager.Dnf:
            {
                // dnf check-update: 100 = updates available, 0 = none.
                var r = await RunAsync("dnf", ["-q", "check-update"], ct).ConfigureAwait(false);
                return r.ExitCode switch
                {
                    100 => UpgradableListParsers.ParseDnf(r.StandardOutput),
                    0 => [],
                    _ => throw Failed("dnf", r),
                };
            }

            case LinuxPackageManager.Zypper:
            {
                var r = await RunAsync("zypper", ["-q", "list-updates"], ct).ConfigureAwait(false);
                return r.ExitCode == 0 ? UpgradableListParsers.ParseZypper(r.StandardOutput) : throw Failed("zypper", r);
            }

            default:
            {
                if (_tools.Exists("checkupdates"))
                {
                    // checkupdates: 2 = no updates.
                    var r = await RunAsync("checkupdates", [], ct).ConfigureAwait(false);
                    return r.ExitCode switch
                    {
                        0 => UpgradableListParsers.ParsePacman(r.StandardOutput),
                        2 => [],
                        _ => throw Failed("checkupdates", r),
                    };
                }

                // pacman -Qu exits with 1 when nothing is upgradable.
                var q = await RunAsync("pacman", ["-Qu"], ct).ConfigureAwait(false);
                return q.ExitCode == 0 || string.IsNullOrWhiteSpace(q.StandardOutput)
                    ? UpgradableListParsers.ParsePacman(q.StandardOutput)
                    : throw Failed("pacman", q);
            }
        }
    }

    private Task<ProcessResult> RunAsync(string tool, IReadOnlyList<string> args, CancellationToken ct) =>
        _runner.RunAsync(_tools.Find(tool) ?? tool, args, Timeout, ct);

    private static InvalidOperationException Failed(string tool, ProcessResult r) =>
        new($"{tool} could not list upgradable packages (exit code {r.ExitCode}). {r.StandardError.Trim()}".TrimEnd());
}
