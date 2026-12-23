using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform;

/// <summary>
/// Sample machine for UI development and README screenshots. Never touches the system:
/// downloads and installs are simulated with delays.
/// </summary>
internal static class DemoPlatform
{
    public static PlatformServices Create(IAppLog log)
    {
        var fake = new DemoServices();
        return new PlatformServices("Demo", fake, fake, [new DemoSource()], fake, fake, fake, fake, fake, log);
    }

    private static readonly SystemInfo System = new()
    {
        Os = OsFamily.Windows,
        OsName = "Windows 11 Pro",
        OsVersion = "10.0.26100",
        WindowsBuild = 26100,
        WindowsDisplayVersion = "24H2",
        Architecture = "x64",
        Manufacturer = "HP",
        Model = "HP EliteBook 840 G5",
        BaseboardProduct = "83B2",
    };

    private static readonly IReadOnlyList<DeviceInfo> Devices =
    [
        new() { InstanceId = "demo-gpu", Name = "Intel(R) UHD Graphics 620", DeviceClass = "Display", Manufacturer = "Intel Corporation", DriverVersion = "10.0.19041.868", DriverProvider = "Microsoft", State = DeviceState.Ok, UsesGenericDriver = true, Bus = "PCI", VendorId = "8086", ProductId = "5917", HardwareIds = ["PCI\\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_07"] },
        new() { InstanceId = "demo-nvidia", Name = "NVIDIA GeForce RTX 4060", DeviceClass = "Display", Manufacturer = "NVIDIA", DriverVersion = "32.0.15.6094", DriverDate = new DateOnly(2026, 8, 14), DriverProvider = "NVIDIA", Bus = "PCI", VendorId = "10DE", ProductId = "2882" },
        new() { InstanceId = "demo-wifi", Name = "Intel(R) Dual Band Wireless-AC 8265", DeviceClass = "Net", Manufacturer = "Intel Corporation", DriverVersion = "20.70.16.4", DriverDate = new DateOnly(2020, 10, 12), DriverProvider = "Intel", Bus = "PCI", VendorId = "8086", ProductId = "24FD" },
        new() { InstanceId = "demo-audio", Name = "Conexant ISST Audio", DeviceClass = "MEDIA", Manufacturer = "Conexant", DriverVersion = "9.0.232.40", DriverDate = new DateOnly(2021, 3, 2), DriverProvider = "Conexant", Bus = "HDAUDIO" },
        new() { InstanceId = "demo-sensor", Name = "PCI Data Acquisition and Signal Processing Controller", DeviceClass = null, DriverVersion = null, State = DeviceState.MissingDriver, ProblemCode = 28, Bus = "PCI", VendorId = "8086", ProductId = "9D31" },
        new() { InstanceId = "demo-smartcard", Name = "Unknown device", DeviceClass = null, DriverVersion = null, State = DeviceState.MissingDriver, ProblemCode = 28, Bus = "USB", VendorId = "058F", ProductId = "9540" },
        new() { InstanceId = "demo-bt", Name = "Intel(R) Wireless Bluetooth(R)", DeviceClass = "Bluetooth", Manufacturer = "Intel Corporation", DriverVersion = "23.60.5.10", DriverDate = new DateOnly(2026, 6, 20), DriverProvider = "Intel", Bus = "USB" },
        new() { InstanceId = "demo-touchpad", Name = "Synaptics SMBus TouchPad", DeviceClass = "Mouse", Manufacturer = "Synaptics", DriverVersion = "19.5.10.69", DriverDate = new DateOnly(2025, 11, 3), DriverProvider = "Synaptics", Bus = "ACPI" },
        new() { InstanceId = "demo-chipset", Name = "Intel(R) Serial IO I2C Host Controller - 9D61", DeviceClass = "System", Manufacturer = "Intel Corporation", DriverVersion = "30.100.1724.2", DriverDate = new DateOnly(2025, 4, 1), DriverProvider = "Intel", Bus = "PCI" },
        new() { InstanceId = "demo-ethernet", Name = "Intel(R) Ethernet Connection (4) I219-V", DeviceClass = "Net", Manufacturer = "Intel", DriverVersion = "12.19.2.65", DriverDate = new DateOnly(2026, 2, 12), DriverProvider = "Intel", Bus = "PCI" },
    ];

    private sealed class DemoSource : IDriverSource
    {
        public string Id => "demo";

        public string DisplayName => "Sample catalog";

        public bool IsSupported(SystemInfo system) => true;

        public async Task<IReadOnlyList<DriverOffer>> FindOffersAsync(SystemInfo system, IReadOnlyList<DeviceInfo> devices, IProgress<string>? status, CancellationToken ct)
        {
            foreach (var step in new[] { "Checking HP official catalog", "Checking NVIDIA drivers", "Checking Microsoft Update Catalog" })
            {
                status?.Report(step);
                await Task.Delay(700, ct).ConfigureAwait(false);
            }

            static InstallSpec Exe() => new() { Method = InstallMethod.SilentExe, Arguments = "/s" };
            return
            [
                new() { SourceId = "mucatalog", SourceName = "Microsoft Update Catalog", Title = "Intel Corporation Display Driver Update", Version = "31.0.101.2145", ReleaseDate = new DateOnly(2026, 9, 1), DeviceInstanceId = "demo-gpu", Category = "Graphics", Install = Exe() },
                new() { SourceId = "hp", SourceName = "HP official catalog", Title = "Intel Video Driver and Control Panel", Version = "31.0.101.2130", ReleaseDate = new DateOnly(2024, 11, 12), DeviceInstanceId = "demo-gpu", Category = "Graphics", Install = Exe() },
                new() { SourceId = "nvidia", SourceName = "NVIDIA", Title = "GeForce Game Ready Driver", Version = "621.47", ComparableVersion = "32.0.16.2147", NewerThanInstalled = true, ReleaseDate = new DateOnly(2026, 12, 1), DeviceInstanceId = "demo-nvidia", Category = "Graphics", Install = Exe() },
                new() { SourceId = "hp", SourceName = "HP official catalog", Title = "Intel WLAN Driver", Version = "23.110.0.5", ReleaseDate = new DateOnly(2026, 10, 7), DeviceInstanceId = "demo-wifi", Category = "Network", Install = Exe() },
                new() { SourceId = "hp", SourceName = "HP official catalog", Title = "Conexant HD Audio Driver - Kaby Lake", Version = "9.0.234.10", ReleaseDate = new DateOnly(2025, 5, 22), DeviceInstanceId = "demo-audio", Category = "Audio", Install = Exe() },
                new() { SourceId = "hp", SourceName = "HP official catalog", Title = "Intel Dynamic Platform and Thermal Framework Driver", Version = "8.7.10401.16510", ReleaseDate = new DateOnly(2025, 1, 15), DeviceInstanceId = "demo-sensor", Category = "Chipset", Install = Exe() },
                new() { SourceId = "hp", SourceName = "HP official catalog", Title = "HP Firmware Pack (Q78)", Version = "01.31.00", ReleaseDate = new DateOnly(2026, 11, 18), Category = "BIOS", IsFirmware = true, Install = Exe() },
            ];
        }
    }

    private sealed class DemoServices : ISystemInfoProvider, IDeviceInventory, IDownloader, ISignatureVerifier, IDriverInstaller, IRestorePointService, IElevation
    {
        public bool IsSupported => true;

        public bool CanInstall => true;

        public bool IsElevated => true;

        public Task<SystemInfo> GetAsync(CancellationToken ct) => Task.FromResult(System);

        public async Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken ct)
        {
            await Task.Delay(600, ct).ConfigureAwait(false);
            return Devices;
        }

        public async Task<string> DownloadAsync(DownloadSpec spec, string destinationDirectory, IProgress<DownloadProgress>? progress, CancellationToken ct)
        {
            for (var i = 1; i <= 20; i++)
            {
                await Task.Delay(60, ct).ConfigureAwait(false);
                progress?.Report(new DownloadProgress(i * 5, 100));
            }

            return Path.Combine(destinationDirectory, spec.FileName);
        }

        public SignatureResult Verify(string filePath, string? expectedSigner) => new(true, expectedSigner, null);

        public async Task<InstallResult> InstallAsync(DriverOffer offer, string? downloadedFile, string workDirectory, IProgress<InstallProgress>? progress, CancellationToken ct)
        {
            await Task.Delay(1200, ct).ConfigureAwait(false);
            return new InstallResult(offer, offer.Category == "Graphics" ? InstallStage.SucceededRebootRequired : InstallStage.Succeeded, 0, null);
        }

        public async Task<bool> CreateAsync(string description, CancellationToken ct)
        {
            await Task.Delay(800, ct).ConfigureAwait(false);
            return true;
        }

        public bool TryRelaunchElevated(IReadOnlyList<string> arguments) => false;
    }
}
