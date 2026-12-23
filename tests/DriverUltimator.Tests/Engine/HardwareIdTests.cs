using DriverUltimator.Core.Matching;

namespace DriverUltimator.Tests.Engine;

public class HardwareIdTests
{
    [Fact]
    public void Parses_pci_ids()
    {
        var id = HardwareId.TryParse(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_07");

        Assert.NotNull(id);
        Assert.Equal("PCI", id.Bus);
        Assert.Equal("8086", id.Vendor);
        Assert.Equal("5917", id.Device);
        Assert.Equal("83B2103C", id.SubSys);
        Assert.Equal("07", id.Revision);
    }

    [Fact]
    public void Parses_usb_ids_case_insensitively()
    {
        var id = HardwareId.TryParse(@"usb\vid_17e9&pid_433f&mi_00");

        Assert.NotNull(id);
        Assert.Equal("USB", id.Bus);
        Assert.Equal("17E9", id.Vendor);
        Assert.Equal("433F", id.Device);
    }

    [Fact]
    public void Same_chip_ignores_subsystem()
    {
        var a = HardwareId.TryParse(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C")!;
        var b = HardwareId.TryParse(@"PCI\VEN_8086&DEV_5917&SUBSYS_824B103C")!;

        Assert.True(a.SameChip(b));
    }

    [Theory]
    [InlineData(@"ACPI\HPQ6001")]
    [InlineData("")]
    [InlineData(null)]
    public void Ids_without_vendor_and_device_return_null(string? raw)
    {
        Assert.Null(HardwareId.TryParse(raw));
    }
}
