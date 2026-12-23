using DriverUltimator.Core.Engine;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Linux;
using DriverUltimator.Core.Sources.Linux;
using DriverUltimator.Tests.Platform.Linux;

namespace DriverUltimator.Tests.Sources.Linux;

public class UbuntuDriversSourceTests
{
    private const string NvidiaPolicy = """
        nvidia-driver-550:
          Installed: (none)
          Candidate: 550.120-0ubuntu0.24.04.1
          Version table:
             550.120-0ubuntu0.24.04.1 500
                500 http://archive.ubuntu.com/ubuntu noble-updates/restricted amd64 Packages
        """;

    private static UbuntuDriversSource Source(FakeProcessRunner runner) =>
        new(runner, new ListLog(), new ToolLocator(new FakeFileSystem().Tool("/usr/bin/ubuntu-drivers"), null));

    private static FakeProcessRunner Runner() => new FakeProcessRunner()
        .On("ubuntu-drivers devices", Fixture.Read("linux", "ubuntu-drivers-devices.txt"))
        .On("dpkg-query -W -f=${Status} bcmwl-kernel-source", "install ok installed")
        .On("dpkg-query -W -f=${Status} nvidia-driver-550", string.Empty, exitCode: 1, stderr: "dpkg-query: no packages found matching nvidia-driver-550")
        .On("apt-cache policy nvidia-driver-550", NvidiaPolicy)
        .On("dpkg-query -W -f=${Status} oem-somerville-tentacool-meta", "deinstall ok config-files")
        .On("apt-cache policy oem-somerville-tentacool-meta", "oem-somerville-tentacool-meta:\n  Installed: (none)\n  Candidate: (none)\n");

    [Fact]
    public async Task Recommended_uninstalled_package_becomes_an_offer_for_the_pci_device()
    {
        var offers = await Source(Runner()).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken);

        var nv = Assert.Single(offers);
        Assert.Equal("ubuntu-drivers", nv.SourceId);
        Assert.Equal("Ubuntu additional drivers", nv.SourceName);
        Assert.Equal("nvidia-driver-550 for NVIDIA Corporation GP107M [GeForce GTX 1050 Mobile]", nv.Title);
        Assert.Equal("550.120-0ubuntu0.24.04.1", nv.Version);
        Assert.Equal("pci:0000:01:00.0", nv.DeviceInstanceId);
        Assert.True(nv.NewerThanInstalled);
        Assert.Equal("Graphics", nv.Category);
        Assert.Equal(["apt-get", "install", "-y", "nvidia-driver-550"], nv.Install.Command);
        Assert.Equal(InstallMethod.LinuxCommand, nv.Install.Method);
    }

    [Fact]
    public async Task Offer_attaches_to_the_inventory_device_with_the_same_instance_id()
    {
        var offers = await Source(Runner()).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken);
        var gpu = new DeviceInfo { InstanceId = "pci:0000:01:00.0", Name = "GP107M", DriverName = "nouveau", DriverVersion = "6.8.0-49-generic" };

        var result = ScanEngine.Merge(LinuxTestSystems.Ubuntu, [gpu], offers, []);

        Assert.Equal(DriverStatus.UpdateAvailable, Assert.Single(result.Devices).Status);
        Assert.Empty(result.StandaloneOffers);
    }

    [Fact]
    public void Parser_reads_blocks_tags_and_pci_slots()
    {
        var devices = UbuntuDriversParser.Parse(Fixture.Read("linux", "ubuntu-drivers-devices.txt"));

        Assert.Equal(3, devices.Count);
        Assert.Equal("0000:03:00.0", devices[0].PciSlot);
        Assert.Equal("pci:v000014E4d000043B1sv0000103Csd0000804Abc02sc80i00", devices[0].Modalias);
        Assert.Equal("BCM4352 802.11ac Dual Band Wireless Network Adapter", devices[0].Model);

        var nv = devices[1];
        Assert.Equal(5, nv.Drivers.Count);
        Assert.Equal("nvidia-driver-550", Assert.Single(nv.Drivers, d => d.IsRecommended).Package);
        Assert.True(nv.Drivers[^1].IsBuiltin);
        Assert.Equal(["distro", "free", "builtin"], nv.Drivers[^1].Tags);

        Assert.Null(devices[2].PciSlot);
    }

    [Fact]
    public void Non_pci_devices_become_standalone_offers()
    {
        var dmi = UbuntuDriversParser.Parse(Fixture.Read("linux", "ubuntu-drivers-devices.txt"))[2];
        var offer = Source(new FakeProcessRunner()).ToOffer(dmi, dmi.Drivers[0], "1.0");

        Assert.Null(offer.DeviceInstanceId);
        Assert.Equal("Driver", offer.Category);
    }

    [Theory]
    [InlineData("install ok installed", true)]
    [InlineData("hold ok installed", true)]
    [InlineData("install ok installedinstall ok installed", true)]
    [InlineData("deinstall ok config-files", false)]
    [InlineData("install ok half-installed", false)]
    [InlineData("install ok unpacked", false)]
    public void Held_packages_count_as_installed(string status, bool expected) =>
        Assert.Equal(expected, UbuntuDriversSource.IsInstalledStatus(status));

    [Fact]
    public async Task A_held_recommended_driver_is_not_offered_again()
    {
        var runner = Runner().On("dpkg-query -W -f=${Status} nvidia-driver-550", "hold ok installed");

        Assert.Empty(await Source(runner).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Failure_is_reported_with_the_tool_message()
    {
        var runner = new FakeProcessRunner().On("ubuntu-drivers devices", string.Empty, exitCode: 1, stderr: "ERROR: apt cache is broken");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Source(runner).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken));
        Assert.Contains("apt cache is broken", ex.Message, StringComparison.Ordinal);
    }
}
