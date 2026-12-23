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
