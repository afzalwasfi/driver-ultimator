using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;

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
        return new PlatformServices("Demo", fake, fake, [new DemoSource()], fake, fake, fake, fake, fake, log)
        {
            Finder = new DriverFinder([new DemoModelCatalog()], new DemoDriverSearch(), log),
        };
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

    private static DriverOffer SampleDriver(string source, string sourceName, string title, string version, DateOnly date, string category, long size, bool firmware = false) => new()
    {
        SourceId = source,
        SourceName = sourceName,
        Title = title,
        Version = version,
        ReleaseDate = date,
        Category = category,
        IsFirmware = firmware,
        Download = new DownloadSpec
        {
            Url = new Uri($"https://example.invalid/{source}/{Uri.EscapeDataString(title)}.exe"),
            FileName = string.Concat(title.Where(char.IsLetterOrDigit)).ToLowerInvariant() + ".exe",
            SizeBytes = size,
        },
        Install = new InstallSpec { Method = InstallMethod.SilentExe, Arguments = "/s" },
    };

    /// <summary>Three sample models, one per vendor, so the search screens can be shown without a network.</summary>
    private sealed class DemoModelCatalog : IModelCatalog
    {
        private static readonly ModelMatch[] Models =
        [
            new("demo", "HP", "HP EliteBook 840 G5 Notebook PC", "83B2") { Aliases = ["HP EliteBook 840 G5 Healthcare Edition"] },
            new("demo", "HP", "HP EliteBook 850 G5 Notebook PC", "83B2"),
            new("demo", "Dell", "Latitude 7420", "0A20"),
            new("demo", "Lenovo", "ThinkPad T480", "20L5") { Aliases = ["20L6"] },
        ];

        public string Id => "demo";

        public string DisplayName => "Sample catalog";

        public async Task<IReadOnlyList<ModelMatch>> FindModelsAsync(string query, int limit, CancellationToken ct)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return [.. Models.Where(m => words.All(w => (m.Name + " " + m.Key).Contains(w, StringComparison.OrdinalIgnoreCase))).Take(limit)];
        }

        public Task<IReadOnlyList<CatalogOs>> GetOsOptionsAsync(ModelMatch model, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CatalogOs>>(
            [
                new("11.0.24h2", "Windows 11, version 24H2", true, 26100),
                new("10.0.22h2", "Windows 10, version 22H2", false, 19045),
            ]);

        public async Task<IReadOnlyList<DriverOffer>> GetDriversAsync(ModelMatch model, CatalogOs os, IProgress<string>? status, CancellationToken ct)
        {
            status?.Report($"Reading the {model.Vendor} catalog for {model.Name}");
            await Task.Delay(900, ct).ConfigureAwait(false);
            var source = model.Vendor.ToLowerInvariant();
            var name = $"{model.Vendor} official catalog";
            return
            [
                SampleDriver(source, name, "Intel Chipset Installation Utility", "10.1.5.3", new DateOnly(2025, 2, 11), "Chipset", 4_812_000),
                SampleDriver(source, name, "Intel Video Driver and Control Panel", "31.0.101.2130", new DateOnly(2024, 11, 12), "Graphics", 540_200_000),
                SampleDriver(source, name, "Conexant HD Audio Driver", "9.0.234.10", new DateOnly(2025, 5, 22), "Audio", 61_400_000),
                SampleDriver(source, name, "Intel WLAN Driver", "23.110.0.5", new DateOnly(2026, 10, 7), "Network", 38_900_000),
                SampleDriver(source, name, "Intel Bluetooth Driver", "23.110.0.3", new DateOnly(2026, 10, 7), "Network", 12_300_000),
                SampleDriver(source, name, "Synaptics Touchpad Driver", "19.5.10.69", new DateOnly(2025, 11, 3), "Keyboard, Mouse and Input Devices", 18_700_000),
                SampleDriver(source, name, "Realtek Card Reader Driver", "10.0.22621.21357", new DateOnly(2024, 6, 3), "Storage", 9_100_000),
                SampleDriver(source, name, "System BIOS", "01.31.00", new DateOnly(2026, 11, 18), "BIOS", 28_400_000, firmware: true),
            ];
        }
    }

    private sealed class DemoDriverSearch : IDriverSearch
    {
        public string Id => "mucatalog";

        public string DisplayName => "Microsoft Update Catalog";

        public async Task<IReadOnlyList<DriverOffer>> SearchAsync(string query, int limit, IProgress<string>? status, CancellationToken ct)
        {
            await Task.Delay(800, ct).ConfigureAwait(false);
            const string name = "Microsoft Update Catalog";
            DriverOffer[] all =
            [
                SampleDriver("mucatalog", name, "Intel - Net - 23.110.0.5", "23.110.0.5", new DateOnly(2026, 10, 2), "Network", 37_600_000) with { Description = "Windows 11 Client, version 24H2 and later, Servicing Drivers" },
                SampleDriver("mucatalog", name, "Intel - Net - 23.100.0.4", "23.100.0.4", new DateOnly(2026, 7, 14), "Network", 37_100_000) with { Description = "Windows 10, version 1903 and later, Servicing Drivers" },
                SampleDriver("mucatalog", name, "Intel - Bluetooth - 23.110.0.3", "23.110.0.3", new DateOnly(2026, 10, 2), "Network", 11_800_000) with { Description = "Windows 11 Client, version 24H2 and later, Servicing Drivers" },
            ];
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Any(w => w.Contains("intel", StringComparison.OrdinalIgnoreCase) || w.Contains("wi", StringComparison.OrdinalIgnoreCase) || w.Contains("ax", StringComparison.OrdinalIgnoreCase))
                ? [.. all.Take(limit)]
                : [];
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
