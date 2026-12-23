using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Tests.Platform.Linux;

public class LinuxDriverInstallerTests
{
    private static DriverOffer Offer(IReadOnlyList<string> command, string category = "Driver", bool firmware = false) => new()
    {
        SourceId = "packages",
        SourceName = "System driver packages",
        Title = command[^1],
        Version = "1.0",
        Category = category,
        IsFirmware = firmware,
        Install = new InstallSpec { Method = InstallMethod.LinuxCommand, Command = command },

        // As PackageManagerSource sets it for a package that is neither a kernel nor microcode.
        MayRequireReboot = false,
    };

    private static FakeFileSystem Tools() => new FakeFileSystem()
        .Tool("/usr/bin/pkexec").Tool("/usr/bin/fwupdmgr").Tool("/usr/bin/apt-get").Tool("/usr/bin/env").Tool("/usr/bin/xdg-open");

    private static LinuxDriverInstaller Installer(FakeProcessRunner runner, FakeFileSystem fs, bool root = false, ListLog? log = null) =>
        new(runner, log ?? new ListLog(), fs, new ToolLocator(fs, null), () => root);

    private static Task<InstallResult> InstallAsync(LinuxDriverInstaller installer, DriverOffer offer) =>
        installer.InstallAsync(offer, null, ".", null, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Runs_through_pkexec_when_not_root_with_a_60_minute_timeout()
    {
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/fwupdmgr update -y --no-reboot-check abc", "Successfully installed firmware");

        var result = await InstallAsync(Installer(runner, Tools()), Offer(["fwupdmgr", "update", "-y", "--no-reboot-check", "abc"], "Firmware", firmware: true));

        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
        var call = Assert.Single(runner.Calls, c => c.FileName == "/usr/bin/pkexec");
        Assert.Equal(TimeSpan.FromMinutes(60), call.Timeout);
    }

    [Fact]
    public async Task Firmware_on_an_encrypted_disk_warns_before_running_and_still_installs()
    {
        var fs = Tools().Tool("/usr/bin/lsblk");
        var runner = new FakeProcessRunner()
            .On("lsblk -J -o NAME,TYPE,FSTYPE", Fixture.Read("linux", "lsblk-luks.json"))
            .On("pkexec /usr/bin/fwupdmgr update -y --no-reboot-check abc", "Successfully installed firmware");
        var reports = new List<InstallProgress>();
        var offer = Offer(["fwupdmgr", "update", "-y", "--no-reboot-check", "abc"], "Firmware", firmware: true);

        var result = await Installer(runner, fs).InstallAsync(offer, null, ".", new SyncProgress<InstallProgress>(reports.Add), TestContext.Current.CancellationToken);

        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
        Assert.StartsWith("Disk encryption is on. Have your recovery passphrase or key ready before firmware updates.", Assert.Single(reports).Message, StringComparison.Ordinal);
        Assert.Equal(["lsblk -J -o NAME,TYPE,FSTYPE", "pkexec /usr/bin/fwupdmgr update -y --no-reboot-check abc"], runner.CommandLines);
    }

    [Fact]
    public async Task Packages_do_not_look_at_disk_encryption()
    {
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/env DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install -y x", "ok");
        var reports = new List<InstallProgress>();

        await Installer(runner, Tools()).InstallAsync(Offer(["apt-get", "install", "-y", "x"]), null, ".", new SyncProgress<InstallProgress>(reports.Add), TestContext.Current.CancellationToken);

        Assert.Equal("Waiting for the administrator password", Assert.Single(reports).Message);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task Microcode_needs_a_restart_without_a_reboot_required_file()
    {
        var fs = Tools().Tool("/usr/bin/dnf");
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/dnf upgrade -y microcode_ctl", "Complete!");

        var result = await InstallAsync(Installer(runner, fs), Offer(["dnf", "upgrade", "-y", "microcode_ctl"]));

        Assert.True(result.RebootRequired);
    }

    [Fact]
    public async Task Arch_full_update_with_only_microcode_needs_a_restart()
    {
        var fs = Tools().Tool("/usr/bin/pacman");
        var source = new DriverUltimator.Core.Sources.Linux.PackageManagerSource(new FakeProcessRunner(), new ListLog(), new ToolLocator(fs, null));
        var offer = source.ArchFullUpdateOffer([new("intel-ucode", "20241112-1", "20240910-1")]);
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/pacman -Syu --noconfirm", "ok");

        var result = await InstallAsync(Installer(runner, fs), offer);

        Assert.Equal("System", offer.Category);
        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
    }

    [Fact]
    public async Task Arch_full_update_with_only_mesa_needs_no_restart()
    {
        var fs = Tools().Tool("/usr/bin/pacman");
        var source = new DriverUltimator.Core.Sources.Linux.PackageManagerSource(new FakeProcessRunner(), new ListLog(), new ToolLocator(fs, null));
        var offer = source.ArchFullUpdateOffer([new("mesa", "1:24.3.1-1", "1:24.2.7-1")]);
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/pacman -Syu --noconfirm", "ok");

        Assert.Equal(InstallStage.Succeeded, (await InstallAsync(Installer(runner, fs), offer)).Stage);
    }

    [Fact]
    public async Task Apt_installs_never_stop_at_a_configuration_file_question()
    {
        var runner = new FakeProcessRunner().On("env DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install --only-upgrade -y bluez", "ok");

        await InstallAsync(Installer(runner, Tools(), root: true), Offer(["apt-get", "install", "--only-upgrade", "-y", "bluez"]));

        Assert.Equal(
            ["DEBIAN_FRONTEND=noninteractive", "/usr/bin/apt-get", "-o", "Dpkg::Options::=--force-confdef", "-o", "Dpkg::Options::=--force-confold", "install", "--only-upgrade", "-y", "bluez"],
            Assert.Single(runner.Calls).Arguments);
    }

    [Fact]
    public async Task Runs_directly_as_root_and_keeps_apt_non_interactive()
    {
        var runner = new FakeProcessRunner().On("env DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install -y bcmwl-kernel-source", "Setting up bcmwl-kernel-source");
        var log = new ListLog();

        var result = await InstallAsync(Installer(runner, Tools(), root: true, log), Offer(["apt-get", "install", "-y", "bcmwl-kernel-source"]));

        Assert.Equal(InstallStage.Succeeded, result.Stage);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(log.Lines, l => l.Contains("Setting up bcmwl-kernel-source", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reboot_required_file_turns_success_into_restart_needed()
    {
        var fs = Tools().File("/var/run/reboot-required", "*** System restart required ***\n");
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/env DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install -y bcmwl-kernel-source", "ok");

        var result = await InstallAsync(Installer(runner, fs), Offer(["apt-get", "install", "-y", "bcmwl-kernel-source"]));

        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
    }

    [Fact]
    public async Task Reboot_required_file_is_found_under_a_real_root_path()
    {
        var installer = new LinuxDriverInstaller(
            new FakeProcessRunner().On("pkexec /usr/bin/env DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install -y x", "ok"),
            new ListLog(),
            new RootedFileSystem(Fixture.PathOf("linux", "laptop-root")),
            new ToolLocator(Tools(), null),
            () => false);

        var result = await InstallAsync(installer, Offer(["apt-get", "install", "-y", "x"]));

        Assert.True(result.RebootRequired);
    }

    [Fact]
    public async Task Kernel_packages_need_a_restart()
    {
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/env DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install --only-upgrade -y linux-generic", "ok");

        var result = await InstallAsync(Installer(runner, Tools()), Offer(["apt-get", "install", "--only-upgrade", "-y", "linux-generic"]));

        Assert.True(result.RebootRequired);
    }

    [Fact]
    public async Task Arch_full_update_with_a_kernel_needs_a_restart()
    {
        var fs = Tools().Tool("/usr/bin/pacman");
        var source = new DriverUltimator.Core.Sources.Linux.PackageManagerSource(new FakeProcessRunner(), new ListLog(), new ToolLocator(fs, null));
        var offer = source.ArchFullUpdateOffer([new("linux", "6.12.4.arch1-1", "6.12.1.arch1-1")]);
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/pacman -Syu --noconfirm", "ok");

        var result = await InstallAsync(Installer(runner, fs), offer);

        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
    }

    // stderr texts are pkexec's own (polkit src/programs/pkexec.c).
    [Theory]
    [InlineData(126, "Error executing command as another user: Request dismissed", "password prompt was closed")]
    [InlineData(127, "Error executing command as another user: Not authorized\n\nThis incident has been reported.", "permission was not granted")]
    [InlineData(127, "Error executing command as another user: No authentication agent found.", "no polkit authentication agent is running")]
    public async Task Pkexec_refusals_get_clear_messages(int exitCode, string stderr, string expected)
    {
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/fwupdmgr update -y --no-reboot-check abc", string.Empty, exitCode, stderr);

        var result = await InstallAsync(Installer(runner, Tools()), Offer(["fwupdmgr", "update", "-y", "--no-reboot-check", "abc"]));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Equal(exitCode, result.ExitCode);
        Assert.Contains(expected, result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Exit_127_from_the_command_itself_is_not_called_a_pkexec_refusal()
    {
        // env exits 127 when the program it should start is missing; pkexec said nothing.
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/env DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install -y x", string.Empty, 127, "/usr/bin/env: '/usr/bin/apt-get': No such file or directory");

        var result = await InstallAsync(Installer(runner, Tools()), Offer(["apt-get", "install", "-y", "x"]));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Equal("apt-get failed with exit code 127. /usr/bin/env: '/usr/bin/apt-get': No such file or directory", result.Message);
    }

    [Fact]
    public async Task Command_failure_reports_the_tool_and_its_error()
    {
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/env DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold install -y nvidia-driver-550", string.Empty, 100, "E: Unable to locate package nvidia-driver-550");

        var result = await InstallAsync(Installer(runner, Tools()), Offer(["apt-get", "install", "-y", "nvidia-driver-550"]));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Equal("apt-get failed with exit code 100. E: Unable to locate package nvidia-driver-550", result.Message);
    }

    [Fact]
    public async Task Without_pkexec_and_not_root_nothing_runs()
    {
        var runner = new FakeProcessRunner();
        var fs = new FakeFileSystem().Tool("/usr/bin/fwupdmgr");

        var result = await InstallAsync(Installer(runner, fs), Offer(["fwupdmgr", "update", "-y", "--no-reboot-check", "abc"]));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Contains("pkexec", result.Message, StringComparison.Ordinal);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task Open_url_uses_xdg_open_without_elevation()
    {
        var runner = new FakeProcessRunner().On("xdg-open https://www.nvidia.com/drivers", string.Empty);
        var offer = Offer(["x"]) with { Install = new InstallSpec { Method = InstallMethod.OpenUrl, Url = new Uri("https://www.nvidia.com/drivers") } };

        var result = await InstallAsync(Installer(runner, Tools()), offer);

        Assert.Equal(InstallStage.OpenedInBrowser, result.Stage);
        Assert.Equal("/usr/bin/xdg-open", Assert.Single(runner.Calls).FileName);
    }

    [Fact]
    public async Task Windows_install_methods_fail_clearly()
    {
        var offer = Offer(["x"]) with { Install = new InstallSpec { Method = InstallMethod.SilentExe, Arguments = "/s" } };

        var result = await InstallAsync(Installer(new FakeProcessRunner(), Tools()), offer);

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Contains("cannot be installed on Linux", result.Message, StringComparison.Ordinal);
    }

    /// <summary>Reports on the calling thread, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
