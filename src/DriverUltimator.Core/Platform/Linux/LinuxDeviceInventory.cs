using System.Globalization;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// Lists PCI devices (from <c>lspci -vmmnnk -D</c>, or sysfs when lspci is not installed) and USB
/// devices (sysfs, named by <c>lsusb</c>), with the kernel driver bound to each.
/// IDs follow the Windows hardware-ID style so cross-platform matching works.
/// </summary>
public sealed class LinuxDeviceInventory : IDeviceInventory
{
    private const string PciDevicesPath = "/sys/bus/pci/devices";
    private const string UsbDevicesPath = "/sys/bus/usb/devices";
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(30);

    private readonly IProcessRunner _runner;
    private readonly IAppLog _log;
    private readonly ILinuxFileSystem _fs;
    private readonly ToolLocator _tools;
    private readonly Dictionary<string, string?> _moduleVersions = new(StringComparer.Ordinal);

    /// <param name="runner">Runs lspci, lsusb and modinfo.</param>
    /// <param name="log">Receives warnings when a tool is missing or fails.</param>
    /// <param name="rootPath">Root of the file tree to read; "/" on a real system.</param>
    public LinuxDeviceInventory(IProcessRunner runner, IAppLog log, string rootPath = "/")
        : this(runner, log, new RootedFileSystem(rootPath))
    {
    }

    internal LinuxDeviceInventory(IProcessRunner runner, IAppLog log, ILinuxFileSystem fs)
    {
        _runner = runner;
        _log = log;
        _fs = fs;
        _tools = ToolLocator.ForRoot(fs);
    }

    /// <summary>Absolute path when found: modinfo lives in /usr/sbin or /sbin, which is often not on a user's PATH.</summary>
    private string Tool(string name) => _tools.Find(name) ?? name;

    public async Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken ct)
    {
        var kernel = await KernelRelease.GetAsync(_fs, _runner, ct).ConfigureAwait(false) ?? "unknown";

        var pci = await ReadPciAsync(ct).ConfigureAwait(false);
        var devices = new List<DeviceInfo>(pci.Count + 16);
        foreach (var record in pci)
        {
            var version = record.Driver is null ? null : await ModuleVersionAsync(record.Driver, record.Modules, ct).ConfigureAwait(false);
            devices.Add(PciDeviceMapper.ToDevice(record, version, kernel));
        }

        var names = await ReadUsbNamesAsync(ct).ConfigureAwait(false);
        foreach (var usb in ReadUsbFromSysfs())
        {
            names.TryGetValue((usb.BusNumber, usb.DeviceNumber), out var lsusbName);
            var version = usb.BoundDrivers.Count == 0 ? null : await ModuleVersionAsync(usb.BoundDrivers[0], [], ct).ConfigureAwait(false);
            devices.Add(UsbDeviceMapper.ToDevice(usb, lsusbName, version, kernel));
        }

        return devices;
    }

    private async Task<IReadOnlyList<PciRecord>> ReadPciAsync(CancellationToken ct)
    {
        var result = await _runner.TryRunAsync(Tool("lspci"),["-vmmnnk", "-D"], ToolTimeout, ct).ConfigureAwait(false);
        if (result is null)
        {
            _log.Warn("lspci is not installed, so PCI devices are read from sysfs and will have no names. Install pciutils for better results.");
        }
        else if (result.ExitCode != 0)
        {
            _log.Warn($"lspci failed with exit code {result.ExitCode}: {result.StandardError.Trim()}. Reading PCI devices from sysfs instead.");
        }
        else
        {
            var parsed = LspciParser.Parse(result.StandardOutput);
            if (parsed.Count > 0)
            {
                return parsed;
            }

            _log.Warn("lspci listed no devices. Reading PCI devices from sysfs instead.");
        }

        return ReadPciFromSysfs();
    }

    /// <summary>Fallback: /sys/bus/pci/devices/*/{vendor,device,class,subsystem_*,revision} and the driver link.</summary>
    internal IReadOnlyList<PciRecord> ReadPciFromSysfs()
    {
        var records = new List<PciRecord>();
        foreach (var slot in _fs.ListDirectory(PciDevicesPath))
        {
            var dir = PciDevicesPath + "/" + slot;
            var vendor = SysfsHex(dir + "/vendor", 4);
            var device = SysfsHex(dir + "/device", 4);
            if (vendor is null || device is null)
            {
                continue;
            }

            var cls = SysfsHex(dir + "/class", 6);
            records.Add(new PciRecord
            {
                Slot = LspciParser.NormalizeSlot(slot),
                ClassCode = cls?[..4],
                ProgIf = cls?[4..],
                VendorId = vendor,
                DeviceId = device,
                SubVendorId = SysfsHex(dir + "/subsystem_vendor", 4),
                SubDeviceId = SysfsHex(dir + "/subsystem_device", 4),
                Revision = SysfsHex(dir + "/revision", 2),
                Driver = _fs.ReadLinkTargetName(dir + "/driver"),
            });
        }

        return records;
    }

    internal IReadOnlyList<UsbSysfsDevice> ReadUsbFromSysfs()
    {
        var entries = _fs.ListDirectory(UsbDevicesPath);
        var devices = new List<UsbSysfsDevice>();
        foreach (var name in entries)
        {
            // Skip interfaces ("1-2:1.0") and root hubs ("usb1").
            if (name.Contains(':', StringComparison.Ordinal) || name.StartsWith("usb", StringComparison.Ordinal))
            {
                continue;
            }

            var dir = UsbDevicesPath + "/" + name;
            var vendor = SysfsHex(dir + "/idVendor", 4);
            var product = SysfsHex(dir + "/idProduct", 4);
            if (vendor is null || product is null)
            {
                continue;
            }

            var interfaces = entries
                .Where(e => e.StartsWith(name + ":", StringComparison.Ordinal))
                .Select(e => (Class: SysfsHex(UsbDevicesPath + "/" + e + "/bInterfaceClass", 2), Driver: _fs.ReadLinkTargetName(UsbDevicesPath + "/" + e + "/driver")))
                .ToList();

            devices.Add(new UsbSysfsDevice
            {
                Port = name,
                VendorId = vendor,
                ProductId = product,
                Revision = SysfsHex(dir + "/bcdDevice", 4),
                DeviceClass = SysfsHex(dir + "/bDeviceClass", 2),
                BusNumber = SysfsInt(dir + "/busnum"),
                DeviceNumber = SysfsInt(dir + "/devnum"),
                Product = SysfsText(dir + "/product"),
                Manufacturer = SysfsText(dir + "/manufacturer"),
                InterfaceClasses = [.. interfaces.Select(i => i.Class).OfType<string>()],
                BoundDrivers = [.. interfaces.Select(i => i.Driver).OfType<string>().Distinct(StringComparer.Ordinal)],
            });
        }

        return devices;
    }

    private async Task<Dictionary<(int Bus, int Device), string>> ReadUsbNamesAsync(CancellationToken ct)
    {
        var result = await _runner.TryRunAsync(Tool("lsusb"),[], ToolTimeout, ct).ConfigureAwait(false);
        if (result is not { ExitCode: 0 })
        {
            _log.Info("lsusb is not available, so USB devices are named from sysfs only.");
            return [];
        }

        return new Dictionary<(int, int), string>(LsusbParser.Parse(result.StandardOutput));
    }

    /// <summary>
    /// Version from <c>modinfo -F version</c> for the driver (or one of its candidate modules).
    /// Null when no module declares a version; the caller then uses the kernel release.
    /// </summary>
    private async Task<string?> ModuleVersionAsync(string driver, IReadOnlyList<string> modules, CancellationToken ct)
    {
        foreach (var module in new[] { driver }.Concat(modules).Distinct(StringComparer.Ordinal))
        {
            if (!_moduleVersions.TryGetValue(module, out var version))
            {
                var result = await _runner.TryRunAsync(Tool("modinfo"),["-F", "version", module], ToolTimeout, ct).ConfigureAwait(false);
                var text = result is { ExitCode: 0 } ? result.StandardOutput.Trim() : null;
                version = string.IsNullOrEmpty(text) ? null : ProcessRunnerExtensions.SplitLines(text)[0].Trim();
                _moduleVersions[module] = version;
            }

            if (version is not null)
            {
                return version;
            }
        }

        return null;
    }

    private string? SysfsText(string path)
    {
        var text = _fs.ReadAllText(path)?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>Reads "0x8086" or "e0" style values as upper-case hex padded to <paramref name="width"/> digits.</summary>
    private string? SysfsHex(string path, int width)
    {
        var text = SysfsText(path);
        if (text is null)
        {
            return null;
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
        }

        if (text.Length == 0 || text.Length > width || !text.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        return text.ToUpperInvariant().PadLeft(width, '0');
    }

    private int SysfsInt(string path) =>
        int.TryParse(SysfsText(path), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1;
}
