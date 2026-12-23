using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Tests.Platform.Linux;

public class LinuxSystemInfoProviderTests
{
    [Fact]
    public async Task Reads_os_release_kernel_and_dmi_from_the_root()
    {
        var provider = new LinuxSystemInfoProvider(new FakeProcessRunner(), Fixture.PathOf("linux", "laptop-root"));

        var info = await provider.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OsFamily.Linux, info.Os);
        Assert.Equal("Ubuntu 24.04.1 LTS", info.OsName);
        Assert.Equal("6.8.0-49-generic", info.OsVersion);
        Assert.Equal("ubuntu", info.LinuxDistroId);
        Assert.Equal(["debian"], info.LinuxDistroLike);
        Assert.Equal("24.04", info.LinuxDistroVersion);
        Assert.Equal("HP", info.Manufacturer);
        Assert.Equal("HP Pavilion Gaming Laptop 15-cx0xxx", info.Model);
        Assert.Equal("4PH13EA#ABU", info.SystemSku);
        Assert.Equal("84DA", info.BaseboardProduct);
        Assert.Contains(info.Architecture, new[] { "x64", "arm64", "x86", "arm" });
        Assert.Null(info.WindowsBuild);
    }

    [Fact]
    public async Task Lenovo_model_comes_from_product_version_and_machine_type_from_product_name()
    {
        var fs = new FakeFileSystem()
            .File("/etc/os-release", "NAME=\"Fedora Linux\"\nVERSION=\"41 (Workstation Edition)\"\nID=fedora\nVERSION_ID=41\n")
            .File("/proc/sys/kernel/osrelease", "6.11.4-301.fc41.x86_64\n")
            .File("/sys/class/dmi/id/sys_vendor", "LENOVO\n")
            .File("/sys/class/dmi/id/product_name", "20QDCTO1WW\n")
            .File("/sys/class/dmi/id/product_version", "ThinkPad X1 Carbon 7th\n")
            .File("/sys/class/dmi/id/board_name", "20QDCTO1WW\n");

        var info = await new LinuxSystemInfoProvider(new FakeProcessRunner(), fs).GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Fedora Linux 41 (Workstation Edition)", info.OsName);
        Assert.Equal("ThinkPad X1 Carbon 7th", info.Model);
        Assert.Equal("20QD", info.LenovoMachineType);
        Assert.Empty(info.LinuxDistroLike);
        Assert.Null(info.SystemSku);
    }

    [Fact]
    public async Task Falls_back_to_uname_when_proc_is_missing()
    {
        var runner = new FakeProcessRunner().On("uname -r", "6.12.4-arch1-1\n");
        var fs = new FakeFileSystem().File("/usr/lib/os-release", "PRETTY_NAME=\"Arch Linux\"\nID=arch\n");

        var info = await new LinuxSystemInfoProvider(runner, fs).GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Arch Linux", info.OsName);
        Assert.Equal("6.12.4-arch1-1", info.OsVersion);
        Assert.Equal("arch", info.LinuxDistroId);
    }

    [Fact]
    public void Os_release_parser_unquotes_and_splits_lists()
    {
        var parsed = OsReleaseParser.Parse("# comment\r\nID_LIKE=\"rhel centos fedora\"\r\nNAME='Rocky Linux'\r\nPRETTY_NAME=\"Say \\\"hi\\\"\"\r\nbroken line\r\n");

        Assert.Equal(["rhel", "centos", "fedora"], OsReleaseParser.SplitList(parsed["ID_LIKE"]));
        Assert.Equal("Rocky Linux", parsed["NAME"]);
        Assert.Equal("Say \"hi\"", parsed["PRETTY_NAME"]);
        Assert.Equal(3, parsed.Count);
    }
}
