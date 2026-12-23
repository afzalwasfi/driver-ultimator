using System.Text.Json;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Windows;

namespace DriverUltimator.Tests.Platform.Windows;

/// <summary>
/// Uses Win32_PnPEntity / Win32_PnPSignedDriver rows captured from an HP EliteBook 840 G5
/// (serial-number and MAC-derived instance suffixes replaced with zeros).
/// </summary>
public class DeviceMapperTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private static readonly Lazy<IReadOnlyList<DeviceInfo>> Devices = new(() =>
    {
        var entities = JsonSerializer.Deserialize<List<PnpEntityRow>>(Fixture.Read("windows-platform", "pnp-entities.json"), Json)!;
        var drivers = JsonSerializer.Deserialize<List<SignedDriverRow>>(Fixture.Read("windows-platform", "pnp-signed-drivers.json"), Json)!;
        return DeviceMapper.Map(entities, drivers);
    });

    private static DeviceInfo Device(string instancePrefix) =>
        Assert.Single(Devices.Value, d => d.InstanceId.StartsWith(instancePrefix, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Intel_uhd_620_on_basic_display_adapter_is_generic()
    {
        var gpu = Device(@"PCI\VEN_8086&DEV_5917");

        Assert.True(gpu.UsesGenericDriver);
        Assert.Equal("Microsoft Basic Display Adapter", gpu.Name);
        Assert.Equal("Display", gpu.DeviceClass);
        Assert.Equal("PCI", gpu.Bus);
        Assert.Equal("8086", gpu.VendorId);
        Assert.Equal("5917", gpu.ProductId);
        Assert.Equal(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_07", gpu.HardwareIds[0]);
        Assert.Equal("10.0.19041.868", gpu.DriverVersion);
        Assert.Equal("Microsoft", gpu.DriverProvider);
        Assert.Equal("display.inf", gpu.DriverName);
        Assert.Equal(new DateOnly(2006, 6, 21), gpu.DriverDate);
        Assert.Equal(DeviceState.Ok, gpu.State);
        Assert.Null(gpu.ProblemCode);
    }

    [Fact]
    public void Vendor_drivers_are_joined_and_not_generic()
    {
        var wifi = Device(@"PCI\VEN_8086&DEV_24FD");

        Assert.False(wifi.UsesGenericDriver);
        Assert.Equal("Intel(R) Dual Band Wireless-AC 8265", wifi.Name);
        Assert.Equal("20.70.25.2", wifi.DriverVersion);
        Assert.Equal(new DateOnly(2021, 6, 22), wifi.DriverDate);
        Assert.Equal("Intel", wifi.DriverProvider);
        Assert.Equal("oem28.inf", wifi.DriverName);
    }

    [Fact]
    public void Usb_and_hdaudio_ids_are_parsed()
    {
        var bt = Device(@"USB\VID_8087&PID_0A2B");
        Assert.Equal(("USB", "8087", "0A2B"), (bt.Bus, bt.VendorId, bt.ProductId));

        var audio = Device(@"HDAUDIO\FUNC_01&VEN_14F1");
        Assert.Equal(("HDAUDIO", "14F1", "2008"), (audio.Bus, audio.VendorId, audio.ProductId));
        Assert.False(audio.UsesGenericDriver);
    }

    [Fact]
    public void Acpi_devices_keep_the_bus_without_vendor_ids()
    {
        var button = Device(@"ACPI\HPQ6001");

        Assert.Equal("ACPI", button.Bus);
        Assert.Null(button.VendorId);
        Assert.Equal("2.1.17.7", button.DriverVersion);
    }

    [Theory]
    [InlineData(@"SWD\")]
    [InlineData(@"ROOT\")]
    [InlineData(@"STORAGE\VOLUME")]
    [InlineData(@"HTREE\")]
    [InlineData(@"ACPI_HAL\")]
    [InlineData(@"BTH\MS_")]
    [InlineData("{")]
    public void Software_and_virtual_devices_are_dropped(string prefix) =>
        Assert.DoesNotContain(Devices.Value, d => d.InstanceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData(@"PCI\VEN_8086&DEV_15D8")] // Ethernet
    [InlineData(@"PCI\VEN_8086&DEV_15D9")] // Thunderbolt
    [InlineData(@"PCI\VEN_144D&DEV_A808")] // NVMe
    [InlineData(@"PCI\VEN_8086&DEV_9D31")] // Thermal subsystem
    [InlineData(@"USB\VID_04F2&PID_B5EE&MI_00")] // Camera
    [InlineData(@"HID\VID_17EF&PID_608D")] // Mouse
    [InlineData(@"ACPI\PNP0C02\1000")] // Motherboard resources
    [InlineData(@"ACPI\GENUINEINTEL")] // CPU
    [InlineData(@"DISPLAY\DEFAULT_MONITOR")]
    [InlineData(@"UEFI\RES_")] // System firmware
    [InlineData(@"SCSI\DISK")]
    public void Real_hardware_is_kept(string prefix) =>
        Assert.Contains(Devices.Value, d => d.InstanceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Hardware_ids_are_upper_cased()
    {
        var entity = new PnpEntityRow(@"USB\VID_1B3F&PID_2008\5&1C80A72C&0&2", "USB Composite Device", "USB", null, [@"usb\vid_1b3f&pid_2008&rev_0100", " ", @"USB\VID_1B3F&PID_2008"], [@"usb\class_00"], 0, true);

        var device = DeviceMapper.ToDevice(entity, null);

        Assert.Equal([@"USB\VID_1B3F&PID_2008&REV_0100", @"USB\VID_1B3F&PID_2008"], device.HardwareIds);
        Assert.Equal([@"USB\CLASS_00"], device.CompatibleIds);
    }

    // Synthetic rows: this PC has no problem devices, so these mirror what Windows reports for one.
    [Fact]
    public void Code_28_without_driver_is_missing()
    {
        var entity = new PnpEntityRow(@"PCI\VEN_8086&DEV_9D31&SUBSYS_83B2103C&REV_21\3&11583659&0&A2", null, null, null, [@"PCI\VEN_8086&DEV_9D31&SUBSYS_83B2103C&REV_21"], [], 28, true);

        var device = DeviceMapper.ToDevice(entity, null);

        Assert.Equal(DeviceState.MissingDriver, device.State);
        Assert.Equal(28, device.ProblemCode);
        Assert.Equal("Unknown device", device.Name);
        Assert.Null(device.DriverVersion);
        Assert.False(device.UsesGenericDriver);
    }

    [Theory]
    [InlineData(0, true, DeviceState.Ok)]
    [InlineData(null, true, DeviceState.Ok)]
    [InlineData(28, false, DeviceState.MissingDriver)]
    [InlineData(28, true, DeviceState.MissingDriver)]
    [InlineData(1, false, DeviceState.MissingDriver)]
    [InlineData(1, true, DeviceState.Problem)]
    [InlineData(10, true, DeviceState.Problem)]
    [InlineData(31, true, DeviceState.Problem)]
    [InlineData(43, true, DeviceState.Problem)]
    // Not a driver fault: disabled (22), disabled by firmware (29), restart pending (14), being removed (21),
    // prepared for safe removal (47). The installed driver is fine, so the device must not show as missing one.
    [InlineData(22, true, DeviceState.Ok)]
    [InlineData(29, true, DeviceState.Ok)]
    [InlineData(14, true, DeviceState.Ok)]
    [InlineData(21, true, DeviceState.Ok)]
    [InlineData(47, true, DeviceState.Ok)]
    [InlineData(22, false, DeviceState.MissingDriver)]
    public void Problem_codes_map_to_states(int? code, bool hasDriver, DeviceState expected) =>
        Assert.Equal(expected, DeviceMapper.StateOf(code, hasDriver));

    [Fact]
    public void Disabled_device_keeps_its_problem_code()
    {
        var entity = new PnpEntityRow(@"PCI\VEN_8086&DEV_24FD\1", "Wi-Fi", "Net", "Intel", [@"PCI\VEN_8086&DEV_24FD"], [], 22, true);
        var driver = new SignedDriverRow(@"PCI\VEN_8086&DEV_24FD\1", "22.200.0.6", null, "Intel", "oem46.inf");

        var device = DeviceMapper.ToDevice(entity, driver);

        Assert.Equal(DeviceState.Ok, device.State);
        Assert.Equal(22, device.ProblemCode);
    }

    [Fact]
    public void Non_present_devices_are_dropped()
    {
        var entity = new PnpEntityRow(@"USB\VID_0781&PID_5581\1234", "SanDisk", "DiskDrive", null, [@"USB\VID_0781&PID_5581"], [], 45, false);

        Assert.Empty(DeviceMapper.Map([entity], []));
    }

    [Fact]
    public void Phantom_devices_are_dropped_even_without_a_present_flag()
    {
        // Win32_PnPEntity.Present can be missing (null); code 45 (CM_PROB_PHANTOM) alone says the device is not connected.
        var entity = new PnpEntityRow(@"USB\VID_0781&PID_5581\1234", "SanDisk", "DiskDrive", null, [@"USB\VID_0781&PID_5581"], [], 45, null);

        Assert.Empty(DeviceMapper.Map([entity], []));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void Code_24_devices_are_kept(bool? present)
    {
        // Code 24 also means "not working properly, or does not have all its drivers installed" on present hardware.
        var entity = new PnpEntityRow(@"PCI\VEN_8086&DEV_9D31\1", null, null, null, [@"PCI\VEN_8086&DEV_9D31"], [], 24, present);

        Assert.Single(DeviceMapper.Map([entity], []));
    }

    [Fact]
    public void Present_device_with_code_45_is_kept()
    {
        var entity = new PnpEntityRow(@"USB\VID_0781&PID_5581\1234", "SanDisk", "DiskDrive", null, [@"USB\VID_0781&PID_5581"], [], 45, true);

        Assert.Single(DeviceMapper.Map([entity], []));
    }

    [Fact]
    public void A_device_listed_twice_is_kept_once()
    {
        var row = new PnpEntityRow(@"PCI\VEN_8086&DEV_24FD\1", "Wi-Fi", "Net", "Intel", [@"PCI\VEN_8086&DEV_24FD"], [], 0, true);

        var device = Assert.Single(DeviceMapper.Map([row, row with { DeviceId = @"pci\ven_8086&dev_24fd\1 " }], []));

        Assert.Equal(@"PCI\VEN_8086&DEV_24FD\1", device.InstanceId);
    }

    [Theory]
    [InlineData("Display", "Microsoft Basic Display Adapter", "Microsoft", "display.inf", true)]
    [InlineData("Display", "Standard VGA Graphics Adapter", "Microsoft", "vga.inf", true)]
    [InlineData("Display", "Some renamed adapter", "Microsoft", "display.inf", true)]
    [InlineData("Display", "Intel(R) UHD Graphics 620", "Intel Corporation", "oem40.inf", false)]
    [InlineData("Display", "Microsoft Remote Display Adapter", "Microsoft", "rdpidd.inf", false)]
    [InlineData("MEDIA", "High Definition Audio Device", "Microsoft", "hdaudio.inf", false)]
    [InlineData("System", "Microsoft Basic Display Driver", "Microsoft", "display.inf", false)]
    public void Generic_driver_detection_only_flags_clear_cut_display_cases(string cls, string name, string provider, string inf, bool expected) =>
        Assert.Equal(expected, DeviceMapper.IsGenericDriver(cls, name, provider, inf));

    [Theory]
    [InlineData("20060621000000.******+***", 2006, 6, 21)]
    [InlineData("19680718000000.******+***", 1968, 7, 18)]
    [InlineData("20250806000000.000000-000", 2025, 8, 6)]
    public void Cim_dates_are_parsed_without_time_zone_shift(string cim, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), DeviceMapper.ParseCimDate(cim));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("20061321000000.******+***")]
    public void Bad_cim_dates_are_null(string? cim) => Assert.Null(DeviceMapper.ParseCimDate(cim));
}
