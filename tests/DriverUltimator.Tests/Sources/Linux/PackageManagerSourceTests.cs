using DriverUltimator.Core.Platform.Linux;
using DriverUltimator.Core.Sources.Linux;
using DriverUltimator.Tests.Platform.Linux;

namespace DriverUltimator.Tests.Sources.Linux;

public class PackageManagerSourceTests
{
    private static PackageManagerSource Source(FakeProcessRunner runner, params string[] tools)
    {
        var fs = new FakeFileSystem();
        foreach (var tool in tools)
        {
            fs.Tool("/usr/bin/" + tool);
        }

        return new PackageManagerSource(runner, new ListLog(), new ToolLocator(fs, null));
    }

    [Fact]
    public async Task Apt_offers_one_upgrade_per_driver_package()
    {
        var runner = new FakeProcessRunner().On("apt list --upgradable", Fixture.Read("linux", "apt-list-upgradable.txt"), stderr: "WARNING: apt does not have a stable CLI interface. Use with caution in scripts.");

        var offers = await Source(runner, "apt", "apt-get").FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken);

        Assert.Equal(["intel-microcode", "libgl1-mesa-dri", "linux-firmware", "linux-generic", "linux-image-generic"], offers.Select(o => o.Title));
        var kernel = Assert.Single(offers, o => o.Title == "linux-generic");
        Assert.Equal("6.8.0-51.52", kernel.Version);
        Assert.True(kernel.MayRequireReboot);
        Assert.Equal("Kernel", kernel.Category);
        Assert.Equal(["apt-get", "install", "--only-upgrade", "-y", "linux-generic"], kernel.Install.Command);
        Assert.Contains("from 6.8.0-49.49 to 6.8.0-51.52", kernel.Description, StringComparison.Ordinal);

        var firmware = Assert.Single(offers, o => o.Title == "linux-firmware");
        Assert.False(firmware.MayRequireReboot);
        Assert.False(firmware.IsFirmware);
        Assert.Equal("Firmware", firmware.Category);
        Assert.Null(firmware.DeviceInstanceId);
        Assert.True(firmware.NewerThanInstalled);
        Assert.Equal("Graphics", Assert.Single(offers, o => o.Title == "libgl1-mesa-dri").Category);
        Assert.DoesNotContain(runner.CommandLines, c => c.Contains("update", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dnf_exit_code_100_lists_updates_and_skips_obsoletes()
    {
        var runner = new FakeProcessRunner().On("dnf -q check-update", Fixture.Read("linux", "dnf-check-update.txt"), exitCode: 100);

        var offers = await Source(runner, "dnf").FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken);

        Assert.Equal(
            ["amd-gpu-firmware", "bluez", "kernel", "kernel-core", "kernel-modules", "mesa-dri-drivers", "xorg-x11-drv-nvidia-kmodsrc-and-a-very-long-name"],
            offers.Select(o => o.Title));
        Assert.Equal(["dnf", "upgrade", "-y", "kernel-core"], Assert.Single(offers, o => o.Title == "kernel-core").Install.Command);
        Assert.Equal("3:565.77-1.fc41", offers[^1].Version);
    }

    [Fact]
    public async Task Dnf5_upgrades_heading_does_not_swallow_the_first_package()
    {
        // dnf5 5.2 prints the rows alone; newer dnf5 prints an "Upgrades" heading first.
        var runner = new FakeProcessRunner().On("dnf -q check-update", Fixture.Read("linux", "dnf5-check-upgrade.txt"), exitCode: 100);

        var offers = await Source(runner, "dnf").FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken);

        Assert.Equal(["amd-gpu-firmware", "kernel", "kernel-core", "mesa-dri-drivers"], offers.Select(o => o.Title));
        Assert.Equal("20241210-1.fc41", offers[0].Version);
    }

    [Fact]
    public async Task Dnf_exit_code_0_means_nothing_to_update()
    {
        var runner = new FakeProcessRunner().On("dnf -q check-update", string.Empty);

        Assert.Empty(await Source(runner, "dnf").FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Dnf_error_is_reported()
    {
        var runner = new FakeProcessRunner().On("dnf -q check-update", string.Empty, exitCode: 1, stderr: "Error: Failed to download metadata for repo 'updates'");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Source(runner, "dnf").FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken));
        Assert.Contains("Failed to download metadata", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Zypper_table_is_read_by_column_name()
    {
        var runner = new FakeProcessRunner().On("zypper -q list-updates", Fixture.Read("linux", "zypper-list-updates.txt"));

        var offers = await Source(runner, "zypper").FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken);

        Assert.Equal(["kernel-default", "kernel-firmware-intel"], offers.Select(o => o.Title));
        Assert.Equal("6.4.0-150600.23.30.1", offers[0].Version);
        Assert.Equal(["zypper", "--non-interactive", "update", "kernel-default"], offers[0].Install.Command);
        Assert.Equal([0, 106], offers[0].Install.SuccessExitCodes);
        Assert.Equal([102], offers[0].Install.RebootExitCodes);
    }

    [Fact]
    public async Task Zypper_exit_106_still_lists_the_repositories_it_could_read()
    {
        var runner = new FakeProcessRunner().On(
            "zypper -q list-updates",
            Fixture.Read("linux", "zypper-list-updates.txt"),
            exitCode: 106,
            stderr: "Repository 'NVIDIA' is invalid.\nSome of the repositories have not been refreshed because of an error.");
        var log = new ListLog();
        var fs = new FakeFileSystem().Tool("/usr/bin/zypper");

        var offers = await new PackageManagerSource(runner, log, new ToolLocator(fs, null)).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken);

        Assert.Equal(["kernel-default", "kernel-firmware-intel"], offers.Select(o => o.Title));
        Assert.Contains(log.Lines, l => l.StartsWith("WARN zypper skipped a repository", StringComparison.Ordinal));
    }

    [Fact]
    public void Ignored_pacman_packages_are_left_out_like_checkupdates_does()
    {
        var packages = UpgradableListParsers.ParsePacman("linux 6.12.1.arch1-1 -> 6.12.4.arch1-1 [ignored]\nmesa 1:24.2.7-1 -> 1:24.3.1-1\n");

        Assert.Equal(["mesa"], packages.Select(p => p.Name));
    }

    [Fact]
    public void The_distribution_own_package_manager_wins()
    {
        var tumbleweed = LinuxTestSystems.Ubuntu with { LinuxDistroId = "opensuse-tumbleweed", LinuxDistroLike = ["opensuse", "suse"] };
        var fedora = LinuxTestSystems.Ubuntu with { LinuxDistroId = "fedora", LinuxDistroLike = [] };

        Assert.Equal(LinuxPackageManager.Zypper, Source(new FakeProcessRunner(), "dnf", "zypper").Detect(tumbleweed));
        Assert.Equal(LinuxPackageManager.Dnf, Source(new FakeProcessRunner(), "apt", "apt-get", "dnf").Detect(fedora));
        Assert.Equal(LinuxPackageManager.Apt, Source(new FakeProcessRunner(), "apt", "apt-get", "zypper").Detect(LinuxTestSystems.Ubuntu));
        Assert.Equal(LinuxPackageManager.Dnf, Source(new FakeProcessRunner(), "dnf").Detect(tumbleweed));
    }

    [Fact]
    public async Task Arch_gets_a_single_full_system_update()
    {
        var runner = new FakeProcessRunner().On("checkupdates", Fixture.Read("linux", "pacman-checkupdates.txt"));

        var offers = await Source(runner, "pacman", "checkupdates").FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken);

        var offer = Assert.Single(offers);
        Assert.Equal("Full system update", offer.Title);
        Assert.Equal(["pacman", "-Syu", "--noconfirm"], offer.Install.Command);
        Assert.Equal("6.12.4.arch1-1", offer.Version);
        Assert.True(offer.MayRequireReboot);
        Assert.Equal(DriverPackageMatcher.KernelCategory, offer.Category);
        Assert.Contains("partial upgrade", offer.Description, StringComparison.Ordinal);
        Assert.Contains("mesa 1:24.3.1-1", offer.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("firefox", offer.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Arch_without_checkupdates_uses_pacman_qu_and_exit_1_is_empty()
    {
        var runner = new FakeProcessRunner().On("pacman -Qu", string.Empty, exitCode: 1);

        Assert.Empty(await Source(runner, "pacman").FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken));
        Assert.Equal(["pacman -Qu"], runner.CommandLines);
    }

    [Fact]
    public void Detects_the_package_manager_and_support()
    {
        Assert.Equal(LinuxPackageManager.Apt, Source(new FakeProcessRunner(), "apt", "apt-get", "dnf").Detect());
        Assert.Equal(LinuxPackageManager.Pacman, Source(new FakeProcessRunner(), "pacman").Detect());
        Assert.Null(Source(new FakeProcessRunner()).Detect());
        Assert.False(Source(new FakeProcessRunner(), "dnf").IsSupported(LinuxTestSystems.Windows));
    }

    [Theory]
    [InlineData("linux-firmware", true)]
    [InlineData("firmware-iwlwifi", true)]
    [InlineData("sof-firmware", true)]
    [InlineData("alsa-firmware", true)]
    [InlineData("linux-image-6.8.0-51-generic", true)]
    [InlineData("linux-generic-hwe-24.04", true)]
    [InlineData("kernel", true)]
    [InlineData("kernel-core", true)]
    [InlineData("linux", true)]
    [InlineData("linux-lts", true)]
    [InlineData("mesa-vulkan-drivers", true)]
    [InlineData("nvidia-driver-550", true)]
    [InlineData("nvidia", true)]
    [InlineData("intel-microcode", true)]
    [InlineData("amd64-microcode", true)]
    [InlineData("microcode_ctl", true)]
    [InlineData("xserver-xorg-video-intel", true)]
    [InlineData("bluez-obexd", true)]
    [InlineData("linux-libc-dev", false)]
    [InlineData("linux-headers-generic", true)]
    [InlineData("linux-headers-amd64", true)]
    [InlineData("Mesa-dri", true)]
    [InlineData("Mesa-libGL1", true)]
    [InlineData("ucode-intel", true)]
    [InlineData("ucode-amd", true)]
    [InlineData("xf86-video-amdgpu", true)]
    [InlineData("akmod-nvidia", true)]
    [InlineData("kmod-nvidia-6.12.5-200.fc41.x86_64", true)]
    [InlineData("kernel-headers", false)]
    [InlineData("linuxdoc-tools", false)]
    [InlineData("firefox", false)]
    [InlineData("libnvidiaish", false)]
    public void Matcher_keeps_only_driver_packages(string name, bool expected) =>
        Assert.Equal(expected, DriverPackageMatcher.IsDriverPackage(name));

    [Theory]
    [InlineData("linux-generic", true)]
    [InlineData("kernel-core", true)]
    [InlineData("linux-zen", true)]
    [InlineData("linux-firmware", false)]
    [InlineData("kernel-headers", false)]
    public void Kernel_packages_are_recognised(string name, bool expected) =>
        Assert.Equal(expected, DriverPackageMatcher.IsKernelPackage(name));

    [Fact]
    public void Apt_candidate_none_is_null()
    {
        Assert.Null(UpgradableListParsers.ParseAptCandidate("pkg:\n  Installed: (none)\n  Candidate: (none)\n"));
        Assert.Equal("1.2-3", UpgradableListParsers.ParseAptCandidate("pkg:\r\n  Installed: (none)\r\n  Candidate: 1.2-3\r\n"));
    }
}
