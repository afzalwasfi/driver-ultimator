using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Tests.Platform.Linux;

public class LinuxDeviceInventoryTests
{
    private const string Kernel = "6.8.0-49-generic";

    /// <summary>The laptop's USB devices as sysfs shows them (built in memory: the names contain colons).</summary>
    private static FakeFileSystem LaptopFs()
    {
        var fs = new FakeFileSystem().File("/proc/sys/kernel/osrelease", Kernel + "\n");
        const string usb = "/sys/bus/usb/devices";

        // Root hub: always skipped.
        fs.File($"{usb}/usb1/idVendor", "1d6b\n").File($"{usb}/usb1/idProduct", "0002\n").File($"{usb}/usb1/bDeviceClass", "09\n");
        fs.File($"{usb}/1-0:1.0/bInterfaceClass", "09\n").Link($"{usb}/1-0:1.0/driver", "../../../../../bus/usb/drivers/hub");

        // Bluetooth with no driver bound: must be flagged.
        UsbDevice(fs, "1-10", "0a5c", "6410", "0112", "ff", 1, 4, "BCM20703A1", "Broadcom Corp");
        fs.File($"{usb}/1-10:1.0/bInterfaceClass", "e0\n").File($"{usb}/1-10:1.1/bInterfaceClass", "e0\n").File($"{usb}/1-10:1.2/bInterfaceClass", "ff\n");

        // Camera bound to uvcvideo.
        UsbDevice(fs, "1-5", "04f2", "b5e7", "0012", "ef", 1, 3, "HP Wide Vision HD Camera", "SunplusIT Inc");
        fs.File($"{usb}/1-5:1.0/bInterfaceClass", "0e\n").Link($"{usb}/1-5:1.0/driver", "../../../../../../bus/usb/drivers/uvcvideo");
        fs.File($"{usb}/1-5:1.1/bInterfaceClass", "0e\n").Link($"{usb}/1-5:1.1/driver", "../../../../../../bus/usb/drivers/uvcvideo");

        // Fingerprint reader: vendor-specific and driven from user space, so no driver is normal.
        UsbDevice(fs, "1-9", "06cb", "00bb", "0000", "ff", 1, 2, null, null);
        fs.File($"{usb}/1-9:1.0/bInterfaceClass", "ff\n");
        return fs;
    }

    private static void UsbDevice(FakeFileSystem fs, string port, string vid, string pid, string bcd, string cls, int bus, int dev, string? product, string? manufacturer)
    {
        var dir = "/sys/bus/usb/devices/" + port;
        fs.File(dir + "/idVendor", vid + "\n").File(dir + "/idProduct", pid + "\n").File(dir + "/bcdDevice", bcd + "\n")
          .File(dir + "/bDeviceClass", cls + "\n").File(dir + "/busnum", bus + "\n").File(dir + "/devnum", dev + "\n");
        if (product is not null)
        {
            fs.File(dir + "/product", product + "\n");
        }

        if (manufacturer is not null)
        {
            fs.File(dir + "/manufacturer", manufacturer + "\n");
        }
    }

    private static FakeProcessRunner LaptopRunner() => new FakeProcessRunner()
        .On("lspci -vmmnnk -D", Fixture.Read("linux", "lspci-vmmnnk-laptop.txt"))
        .On("lsusb", Fixture.Read("linux", "lsusb-laptop.txt"))
        .On("modinfo -F version i915", "\n")
        .On("modinfo -F version nvme", "1.0\n")
        .On("modinfo -F version nouveau", "")
        .On("modinfo -F version uvcvideo", "1.1.1\n");

    private static async Task<IReadOnlyList<DeviceInfo>> ScanLaptopAsync(FakeProcessRunner? runner = null, ListLog? log = null) =>
        await new LinuxDeviceInventory(runner ?? LaptopRunner(), log ?? new ListLog(), LaptopFs()).GetDevicesAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Intel_igpu_gets_windows_style_ids_and_kernel_version()
    {
        var gpu = Assert.Single(await ScanLaptopAsync(), d => d.InstanceId == "pci:0000:00:02.0");

        Assert.Equal("CoffeeLake-H GT2 [UHD Graphics 630]", gpu.Name);
        Assert.Equal("Display", gpu.DeviceClass);
        Assert.Equal("Intel Corporation", gpu.Manufacturer);
        Assert.Equal("8086", gpu.VendorId);
        Assert.Equal("3E9B", gpu.ProductId);
        Assert.Equal("PCI", gpu.Bus);
        Assert.Equal("i915", gpu.DriverName);
        Assert.Equal(Kernel, gpu.DriverVersion);
        Assert.Equal(DeviceState.Ok, gpu.State);
        // lspci omits "Rev:" when it is zero; the ID still carries REV_00 like sysfs and Windows.
        Assert.Equal(@"PCI\VEN_8086&DEV_3E9B&SUBSYS_84DA103C&REV_00", gpu.HardwareIds[0]);
        Assert.Equal(@"PCI\VEN_8086&DEV_3E9B&SUBSYS_84DA103C", gpu.HardwareIds[1]);
        Assert.Contains(@"PCI\VEN_8086&DEV_3E9B&CC_030000", gpu.HardwareIds);
        Assert.Contains(@"PCI\VEN_8086&DEV_3E9B", gpu.CompatibleIds);
    }

    [Fact]
    public async Task Nvidia_dgpu_keeps_bracketed_model_name_and_revision()
    {
        var nv = Assert.Single(await ScanLaptopAsync(), d => d.VendorId == "10DE");

        Assert.Equal("pci:0000:01:00.0", nv.InstanceId);
        Assert.Equal("GP107M [GeForce GTX 1050 Mobile]", nv.Name);
        Assert.Equal("1C8D", nv.ProductId);
        Assert.Equal(@"PCI\VEN_10DE&DEV_1C8D&SUBSYS_84DA103C&REV_A1", nv.HardwareIds[0]);
        Assert.Equal("nouveau", nv.DriverName);
        Assert.Equal(DeviceState.Ok, nv.State);
    }

    [Fact]
    public async Task Wifi_card_without_a_bound_driver_is_missing()
    {
        var wifi = Assert.Single(await ScanLaptopAsync(), d => d.InstanceId == "pci:0000:03:00.0");

        Assert.Equal(DeviceState.MissingDriver, wifi.State);
        Assert.Equal("Net", wifi.DeviceClass);
        Assert.Null(wifi.DriverName);
        Assert.Null(wifi.DriverVersion);
        Assert.Equal(@"PCI\VEN_14E4&DEV_43B1&SUBSYS_804A103C&REV_03", wifi.HardwareIds[0]);
    }

    [Fact]
    public async Task Driverless_bridges_and_memory_are_not_reported_missing()
    {
        var devices = await ScanLaptopAsync();

        foreach (var slot in new[] { "0000:00:00.0", "0000:00:14.2", "0000:00:1f.0" })
        {
            var device = Assert.Single(devices, d => d.InstanceId == "pci:" + slot);
            Assert.Equal(DeviceState.Ok, device.State);
            Assert.Equal(Kernel, device.DriverVersion);
        }

        var missing = devices.Where(d => d.State == DeviceState.MissingDriver).Select(d => d.InstanceId).Order(StringComparer.Ordinal);
        Assert.Equal(["pci:0000:03:00.0", "usb:1-10"], missing);
    }

    [Fact]
    public async Task Module_version_is_used_when_the_module_declares_one_and_cached()
    {
        var runner = LaptopRunner();
        var devices = await ScanLaptopAsync(runner);

        Assert.Equal("1.0", Assert.Single(devices, d => d.DriverName == "nvme").DriverVersion);
        Assert.Single(runner.CommandLines, c => c == "modinfo -F version i915");
    }

    [Fact]
    public async Task Usb_devices_are_named_by_lsusb_and_hubs_skipped()
    {
        var usb = (await ScanLaptopAsync()).Where(d => d.Bus == "USB").ToList();

        Assert.Equal(3, usb.Count);
        var bt = Assert.Single(usb, d => d.InstanceId == "usb:1-10");
        Assert.Equal("Broadcom Corp. BCM20703A1 Bluetooth 4.1 + LE", bt.Name);
        Assert.Equal("Bluetooth", bt.DeviceClass);
        Assert.Equal([@"USB\VID_0A5C&PID_6410&REV_0112", @"USB\VID_0A5C&PID_6410"], bt.HardwareIds);
        Assert.Equal(DeviceState.MissingDriver, bt.State);

        var camera = Assert.Single(usb, d => d.InstanceId == "usb:1-5");
        Assert.Equal("Camera", camera.DeviceClass);
        Assert.Equal("uvcvideo", camera.DriverName);
        Assert.Equal("1.1.1", camera.DriverVersion);

        var fingerprint = Assert.Single(usb, d => d.InstanceId == "usb:1-9");
        Assert.Equal(DeviceState.Ok, fingerprint.State);
        Assert.Equal("Synaptics, Inc.", fingerprint.Name);
    }

    [Fact]
    public async Task Usb_device_without_lsusb_falls_back_to_sysfs_strings_then_ids()
    {
        var devices = await new LinuxDeviceInventory(new FakeProcessRunner().On("lspci -vmmnnk -D", ""), new ListLog(), LaptopFs())
            .GetDevicesAsync(TestContext.Current.CancellationToken);

        Assert.Equal("SunplusIT Inc HP Wide Vision HD Camera", Assert.Single(devices, d => d.InstanceId == "usb:1-5").Name);
        Assert.Equal("USB device [06CB:00BB]", Assert.Single(devices, d => d.InstanceId == "usb:1-9").Name);
    }

    [Fact]
    public async Task Without_lspci_pci_devices_come_from_sysfs()
    {
        const string pci = "/sys/bus/pci/devices";
        var fs = new FakeFileSystem().File("/proc/sys/kernel/osrelease", Kernel)
            .File($"{pci}/0000:00:02.0/vendor", "0x8086\n").File($"{pci}/0000:00:02.0/device", "0x3e9b\n")
            .File($"{pci}/0000:00:02.0/class", "0x030000\n").File($"{pci}/0000:00:02.0/subsystem_vendor", "0x103c\n")
            .File($"{pci}/0000:00:02.0/subsystem_device", "0x84da\n").File($"{pci}/0000:00:02.0/revision", "0x00\n")
            .Link($"{pci}/0000:00:02.0/driver", "../../../bus/pci/drivers/i915")
            .File($"{pci}/0000:03:00.0/vendor", "0x14e4\n").File($"{pci}/0000:03:00.0/device", "0x43b1\n")
            .File($"{pci}/0000:03:00.0/class", "0x028000\n").File($"{pci}/0000:03:00.0/revision", "0x03\n")
            .File($"{pci}/0000:00:1f.0/vendor", "0x8086\n").File($"{pci}/0000:00:1f.0/device", "0xa30d\n")
            .File($"{pci}/0000:00:1f.0/class", "0x060100\n");
        var log = new ListLog();

        var devices = await new LinuxDeviceInventory(new FakeProcessRunner(), log, fs).GetDevicesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, devices.Count);
        var gpu = Assert.Single(devices, d => d.InstanceId == "pci:0000:00:02.0");
        Assert.Equal("i915", gpu.DriverName);
        Assert.Equal(@"PCI\VEN_8086&DEV_3E9B&SUBSYS_84DA103C&REV_00", gpu.HardwareIds[0]);
        Assert.Equal("Display device [8086:3E9B]", gpu.Name);

        var wifi = Assert.Single(devices, d => d.InstanceId == "pci:0000:03:00.0");
        Assert.Equal(DeviceState.MissingDriver, wifi.State);
        Assert.Equal(@"PCI\VEN_14E4&DEV_43B1&REV_03", wifi.HardwareIds[0]);

        Assert.Equal(DeviceState.Ok, Assert.Single(devices, d => d.InstanceId == "pci:0000:00:1f.0").State);
        Assert.Contains(log.Lines, l => l.Contains("lspci is not installed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scan_engine_reports_only_the_real_gaps()
    {
        var devices = await ScanLaptopAsync();
        var system = LinuxTestSystems.Ubuntu;

        var result = ScanEngine.Merge(system, devices, [], []);

        Assert.Equal(2, result.Devices.Count(r => r.Status == DriverStatus.MissingNoFix));
        Assert.Equal(devices.Count - 2, result.Devices.Count(r => r.Status == DriverStatus.UpToDate));
    }

    [Fact]
    public void Lspci_parser_reads_every_record_and_repeated_modules()
    {
        var records = LspciParser.Parse(Fixture.Read("linux", "lspci-vmmnnk-laptop.txt"));

        Assert.Equal(14, records.Count);
        var audio = Assert.Single(records, r => r.Slot == "0000:00:1f.3");
        Assert.Equal("0403", audio.ClassCode);
        Assert.Equal("Audio device", audio.ClassName);
        Assert.Equal(["snd_hda_intel", "snd_soc_avs", "snd_sof_pci_intel_cnl"], audio.Modules);
        Assert.Equal("10", audio.Revision);

        var usb = Assert.Single(records, r => r.ClassCode == "0C03");
        Assert.Equal("30", usb.ProgIf);
        Assert.Equal("xhci_hcd", usb.Driver);
    }

    [Fact]
    public void Lspci_parser_tolerates_crlf_missing_domain_and_unknown_tags()
    {
        var records = LspciParser.Parse("Slot:\t00:02.0\r\nClass:\tVGA compatible controller [0300]\r\nFutureTag:\tx\r\nVendor:\tIntel Corporation [8086]\r\nDevice:\tDevice [3e9b]\r\n\r\n");

        var r = Assert.Single(records);
        Assert.Equal("0000:00:02.0", r.Slot);
        Assert.Equal("3E9B", r.DeviceId);
        Assert.Null(r.Driver);
    }

    [Fact]
    public void Lsusb_parser_maps_bus_and_device_numbers()
    {
        var names = LsusbParser.Parse(Fixture.Read("linux", "lsusb-laptop.txt"));

        Assert.Equal("Chicony Electronics Co., Ltd HP Wide Vision HD Camera", names[(1, 3)]);
        Assert.Equal("Synaptics, Inc.", names[(1, 2)]);
        Assert.Equal(5, names.Count);
        Assert.Empty(LsusbParser.Parse("Bus 001 Device 007: ID 1234:5678\n"));
    }

    [Theory]
    [InlineData("0600", true)]
    [InlineData("0601", true)]
    [InlineData("0500", true)]
    [InlineData("0c80", true)]
    [InlineData("0280", false)]
    [InlineData("0300", false)]
    [InlineData("0c05", false)]
    public void Driverless_classes_are_conservative(string classCode, bool driverless) =>
        Assert.Equal(driverless, DeviceClasses.IsNormallyDriverlessPci(classCode));
}
