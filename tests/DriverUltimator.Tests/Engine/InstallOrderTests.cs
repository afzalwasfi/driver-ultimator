using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Tests.Engine;

public class InstallOrderTests
{
    private static DriverOffer Offer(string title, string category, bool firmware = false) => new()
    {
        SourceId = "x",
        SourceName = "x",
        Title = title,
        Version = "1.0",
        Category = category,
        IsFirmware = firmware,
        Install = new InstallSpec { Method = InstallMethod.SilentExe },
    };

    [Theory]
    [InlineData("Intel Chipset Installation Utility", "Chipset", InstallOrder.Platform)]
    [InlineData("Intel Dynamic Platform and Thermal Framework Driver", "Chipset", InstallOrder.Platform)]
    [InlineData("Intel Video Driver and Control Panel", "Graphics", InstallOrder.Graphics)]
    [InlineData("Intel Corporation Display Driver Update", "Video", InstallOrder.Graphics)]
    [InlineData("Intel(R) Corporation - MEDIA - 10.27.0.9", "Sound", InstallOrder.Other)]
    [InlineData("Intel Display Audio", "Audio", InstallOrder.Other)]
    [InlineData("HP Universal Camera Driver", "Keyboard, Mouse and Input Devices", InstallOrder.Other)]
    [InlineData("Intel - net - 22.200.0.6", "Networking", InstallOrder.Network)]
    [InlineData("Intel Driver Update (12.19.2.66)", "Networking", InstallOrder.Network)]
    [InlineData("Intel WLAN Driver", "Network", InstallOrder.Network)]
    [InlineData("Realtek RTL8xxx Wireless LAN Drivers", "Network", InstallOrder.Network)]
    public void Ranks_real_catalog_titles(string title, string category, int expected)
    {
        Assert.Equal(expected, InstallOrder.Rank(Offer(title, category)));
    }

    [Fact]
    public void Firmware_goes_last_whatever_its_title()
    {
        Assert.Equal(InstallOrder.Firmware, InstallOrder.Rank(Offer("Intel Chipset firmware", "Firmware", firmware: true)));
    }

    [Theory]
    [InlineData("Intel Management Engine Firmware - 10/11", "Chipset", InstallOrder.Firmware)]
    [InlineData("ThinkPad Pro Docking Station USB Hub FW Utility (Windows 10 Version 1709 or Later) - 10 [64]", "Docking", InstallOrder.Firmware)]
    [InlineData("BIOS Update Utility - 10/11", "Chipset", InstallOrder.Bios)]
    [InlineData("ThinkPad T480 Update", "BIOS/UEFI", InstallOrder.Bios)]
    [InlineData("HP BIOS and System Firmware (Q78)", "BIOS", InstallOrder.Bios)]
    public void Firmware_the_source_did_not_flag_still_goes_last(string title, string category, int expected)
    {
        var offer = Offer(title, category);

        Assert.True(InstallOrder.LooksLikeFirmware(offer));
        Assert.Equal(expected, InstallOrder.Rank(offer));
    }

    [Theory]
    [InlineData("Intel Management Engine Interface", "Chipset")]
    [InlineData("Realtek Audio Driver - 10 (1809 or Later)/11 (21H2 or Later)", "Audio")]
    [InlineData("Intel Software Guard Extensions Device and Software", "Security")]
    [InlineData("Intel Wireless Bluetooth Driver", "Bluetooth")]
    [InlineData("Symbiose Fw driver", "Other")]
    public void Drivers_are_not_mistaken_for_firmware(string title, string category) =>
        Assert.False(InstallOrder.LooksLikeFirmware(Offer(title, category)));

    [Fact]
    public void Bios_goes_after_other_firmware()
    {
        var bios = Offer("System BIOS Update", "BIOS", firmware: true);
        var dock = Offer("Dock Firmware", "Firmware", firmware: true);
        var chipset = Offer("Intel Chipset Installation Utility", "Chipset");

        Assert.Equal([chipset, dock, bios], InstallOrder.Sort([bios, dock, chipset]));
    }

    [Fact]
    public void Sort_puts_chipset_first_and_network_last_and_is_stable()
    {
        var wifi = Offer("Intel WLAN Driver", "Network");
        var camera = Offer("HP Universal Camera Driver", "Camera");
        var gpu = Offer("Intel Video Driver and Control Panel", "Graphics");
        var audio = Offer("Conexant HD Audio Driver", "Audio");
        var chipset = Offer("Intel Chipset Installation Utility", "Chipset");

        var sorted = InstallOrder.Sort([wifi, camera, gpu, audio, chipset]);

        Assert.Equal([chipset, gpu, camera, audio, wifi], sorted);
    }
}
