using DriverUltimator.Core.Platform.Linux;

namespace DriverUltimator.Tests.Platform.Linux;

public class LinuxSmallServicesTests
{
    [Fact]
    public void Elevation_can_install_with_pkexec_and_never_relaunches()
    {
        var withPkexec = new LinuxElevation(new ToolLocator(new FakeFileSystem().Tool("/usr/bin/pkexec"), null), () => false);
        var without = new LinuxElevation(new ToolLocator(new FakeFileSystem(), null), () => false);
        var root = new LinuxElevation(new ToolLocator(new FakeFileSystem(), null), () => true);

        Assert.True(withPkexec.CanInstall);
        Assert.False(withPkexec.IsElevated);
        Assert.False(without.CanInstall);
        Assert.True(root.CanInstall);
        Assert.False(withPkexec.TryRelaunchElevated(["--scan"]));
    }

    [Fact]
    public void Real_root_check_never_throws()
    {
        var elevation = new LinuxElevation();

        _ = elevation.IsElevated;
        _ = elevation.CanInstall;
        if (OperatingSystem.IsWindows())
        {
            Assert.False(elevation.IsElevated);
        }
    }

    [Fact]
    public async Task Restore_point_runs_timeshift_through_pkexec()
    {
        var fs = new FakeFileSystem().Tool("/usr/bin/timeshift").Tool("/usr/bin/pkexec");
        var runner = new FakeProcessRunner().On("pkexec /usr/bin/timeshift --create --comments Driver Ultimator: before driver updates --tags O --scripted", "Snapshot saved");
        var service = new LinuxRestorePointService(runner, new ListLog(), new ToolLocator(fs, null), () => false);

        Assert.True(service.IsSupported);
        Assert.True(await service.CreateAsync("Driver Ultimator: before driver updates", TestContext.Current.CancellationToken));
        Assert.Equal("Driver Ultimator: before driver updates", runner.Calls[0].Arguments[3]);
    }

    [Fact]
    public async Task Restore_point_failure_returns_false()
    {
        var fs = new FakeFileSystem().Tool("/usr/bin/timeshift");
        var runner = new FakeProcessRunner().On("timeshift --create --comments x --tags O --scripted", string.Empty, 1, "Snapshot device not selected");
        var log = new ListLog();
        var service = new LinuxRestorePointService(runner, log, new ToolLocator(fs, null), () => true);

        Assert.False(await service.CreateAsync("x", TestContext.Current.CancellationToken));
        Assert.Contains(log.Lines, l => l.Contains("Snapshot device not selected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unconfigured_timeshift_fails_at_once_and_its_stdout_reason_is_logged()
    {
        // With --scripted, Timeshift does not wait for a device choice on stdin; it logs the reason and exits 1.
        var fs = new FakeFileSystem().Tool("/usr/bin/timeshift");
        var runner = new FakeProcessRunner().On("timeshift --create --comments x --tags O --scripted", "Select backup device:\nNo snapshot device selected\n", 1);
        var log = new ListLog();
        var service = new LinuxRestorePointService(runner, log, new ToolLocator(fs, null), () => true);

        Assert.False(await service.CreateAsync("x", TestContext.Current.CancellationToken));
        Assert.Contains(log.Lines, l => l.Contains("No snapshot device selected", StringComparison.Ordinal));
    }

    [Fact]
    public void Lsblk_luks_container_means_disk_encryption()
    {
        Assert.True(DiskEncryption.LsblkShowsEncryption(Fixture.Read("linux", "lsblk-luks.json")));
        Assert.False(DiskEncryption.LsblkShowsEncryption(Fixture.Read("linux", "lsblk-plain.json")));
        Assert.False(DiskEncryption.LsblkShowsEncryption("lsblk: unknown column"));
        Assert.False(DiskEncryption.LsblkShowsEncryption(string.Empty));
    }

    [Fact]
    public async Task Crypttab_tpm2_unlock_is_detected_even_without_lsblk()
    {
        var fs = new FakeFileSystem().File("/etc/crypttab", "# <name> <device> <password> <options>\nluks-0b5c UUID=0b5c none tpm2-device=auto,discard\n");

        var state = await DiskEncryption.DetectAsync(new FakeProcessRunner(), fs, new ToolLocator(fs, null), TestContext.Current.CancellationToken);

        Assert.True(state.Encrypted);
        Assert.True(state.TpmUnlock);
    }

    [Fact]
    public async Task A_hung_lsblk_never_stops_the_check()
    {
        var fs = new FakeFileSystem().Tool("/usr/bin/lsblk");

        var state = await DiskEncryption.DetectAsync(new TimingOutRunner(), fs, new ToolLocator(fs, null), TestContext.Current.CancellationToken);

        Assert.False(state.Encrypted);
    }

    [Fact]
    public async Task No_crypttab_and_plain_lsblk_means_no_encryption()
    {
        var fs = new FakeFileSystem().Tool("/usr/bin/lsblk").File("/etc/crypttab", "# none\n");
        var runner = new FakeProcessRunner().On("lsblk -J -o NAME,TYPE,FSTYPE", Fixture.Read("linux", "lsblk-plain.json"));

        var state = await DiskEncryption.DetectAsync(runner, fs, new ToolLocator(fs, null), TestContext.Current.CancellationToken);

        Assert.False(state.Encrypted);
        Assert.False(state.TpmUnlock);
    }

    [Fact]
    public void Restore_point_needs_timeshift()
    {
        var service = new LinuxRestorePointService(new FakeProcessRunner(), new ListLog(), new ToolLocator(new FakeFileSystem(), null), () => false);

        Assert.False(service.IsSupported);
    }

    [Fact]
    public void Signature_verifier_defers_to_the_package_manager()
    {
        var verifier = new LinuxSignatureVerifier();

        Assert.False(verifier.IsSupported);
        var result = verifier.Verify("/tmp/x", "NVIDIA");
        Assert.True(result.IsValid);
        Assert.Equal("package manager", result.Signer);
    }

    [Fact]
    public void Tool_locator_uses_unix_path_entries_and_standard_directories()
    {
        var fs = new FakeFileSystem().Tool("/opt/tools/bin/lspci").Tool("/usr/sbin/pkexec");
        var locator = new ToolLocator(fs, "relative/bin:/opt/tools/bin/:/usr/bin");

        Assert.Equal("/opt/tools/bin/lspci", locator.Find("lspci"));
        Assert.Equal("/usr/sbin/pkexec", locator.Find("pkexec"));
        Assert.Null(locator.Find("fwupdmgr"));
    }

    [Fact]
    public void Rooted_file_system_maps_linux_paths_under_the_root()
    {
        var fs = new RootedFileSystem(Fixture.PathOf("linux", "laptop-root"));

        Assert.Equal("HP", fs.ReadAllText("/sys/class/dmi/id/sys_vendor")?.Trim());
        Assert.Null(fs.ReadAllText("/sys/class/dmi/id/missing"));
        Assert.Contains("dmi", fs.ListDirectory("/sys/class"));
        Assert.Empty(fs.ListDirectory("/nope"));
        Assert.Null(fs.ReadLinkTargetName("/etc/os-release"));
    }

    [Fact]
    public void Rooted_file_system_reads_symlink_targets_on_linux()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creating symbolic links needs Linux (or admin rights on Windows).");

        var dir = Directory.CreateTempSubdirectory("du-sysfs-");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir.FullName, "bus", "pci", "drivers", "i915"));
            var device = Directory.CreateDirectory(Path.Combine(dir.FullName, "devices", "0000:00:02.0"));
            Directory.CreateSymbolicLink(Path.Combine(device.FullName, "driver"), "../../bus/pci/drivers/i915");

            var fs = new RootedFileSystem(dir.FullName);

            Assert.Equal("i915", fs.ReadLinkTargetName("/devices/0000:00:02.0/driver"));
            Assert.Equal(["0000:00:02.0"], fs.ListDirectory("/devices"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>Behaves like <c>ProcessRunner</c> when a tool runs past its timeout.</summary>
    private sealed class TimingOutRunner : DriverUltimator.Core.Abstractions.IProcessRunner
    {
        public Task<DriverUltimator.Core.Models.ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null) =>
            throw new TimeoutException($"{fileName} did not finish within {timeout.TotalSeconds:0} seconds.");
    }
}
