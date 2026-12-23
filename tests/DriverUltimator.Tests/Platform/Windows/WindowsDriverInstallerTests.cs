using System.Runtime.Versioning;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Windows;

namespace DriverUltimator.Tests.Platform.Windows;

/// <summary>Drives every install method against a fake process runner; nothing is ever executed.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDriverInstallerTests : IDisposable
{
    private const string Sys = @"C:\Windows\System32";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "du inst tests (x86) " + Guid.NewGuid().ToString("N"));
    private readonly string _work;
    private readonly FakeRunner _runner = new();
    private readonly List<Uri> _opened = [];
    private readonly List<TimeSpan> _waits = [];

    public WindowsDriverInstallerTests()
    {
        _work = Path.Combine(_root, "work");
        Directory.CreateDirectory(_work);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private WindowsDriverInstaller Installer(bool browserOpens = true)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Windows installer is tested on Windows only.");
        return new(
            _runner,
            NullAppLog.Instance,
            url =>
            {
                _opened.Add(url);
                return browserOpens;
            },
            Sys,
            (wait, _) =>
            {
                _waits.Add(wait);
                return Task.CompletedTask;
            });
    }

    private string Downloaded(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, [0x4D, 0x5A]);
        return path;
    }

    private static DriverOffer Offer(InstallSpec install) => new()
    {
        SourceId = "test",
        SourceName = "Test",
        Title = "Test driver",
        Version = "1.0",
        Install = install,
    };

    private Task<InstallResult> InstallAsync(InstallSpec spec, string? file) =>
        Installer().InstallAsync(Offer(spec), file, _work, null, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Silent_exe_runs_the_file_with_split_arguments()
    {
        var file = Downloaded("setup.exe");

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.SilentExe, Arguments = "/S /v\"/qn REBOOT=ReallySuppress\"" }, file);

        var call = Assert.Single(_runner.Calls);
        Assert.Equal(file, call.FileName);
        Assert.Equal(["/S", "/v/qn REBOOT=ReallySuppress"], call.Arguments);
        Assert.InRange(call.Timeout, WindowsDriverInstaller.InstallTimeout - TimeSpan.FromSeconds(5), WindowsDriverInstaller.InstallTimeout);
        Assert.Equal(InstallStage.Succeeded, result.Stage);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task Reboot_and_failure_codes_are_mapped()
    {
        var file = Downloaded("setup.exe");
        _runner.ExitCodes.Enqueue(3010);
        var reboot = await InstallAsync(new InstallSpec { Method = InstallMethod.SilentExe }, file);
        Assert.Equal(InstallStage.SucceededRebootRequired, reboot.Stage);
        Assert.True(reboot.RebootRequired);

        _runner.ExitCodes.Enqueue(1603);
        var failed = await InstallAsync(new InstallSpec { Method = InstallMethod.SilentExe }, file);
        Assert.Equal(InstallStage.Failed, failed.Stage);
        Assert.Equal(1603, failed.ExitCode);
        Assert.Contains("exit code 1603", failed.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(InstallMethod.SilentExe)]
    [InlineData(InstallMethod.NvidiaSetup)]
    [InlineData(InstallMethod.DellUpdatePackage)]
    public async Task Windows_restart_codes_3010_and_1641_mean_installed_for_every_installer(InstallMethod method)
    {
        // The catalog lists only its own codes (Dell's spec says [2]); 3010 and 1641 still mean success.
        var spec = new InstallSpec { Method = method, RebootExitCodes = [2] };
        _runner.ExitCodes.Enqueue(1641);
        var initiated = await InstallAsync(spec, Downloaded("setup.exe"));
        _runner.ExitCodes.Enqueue(3010);
        var required = await InstallAsync(spec, Downloaded("setup.exe"));

        Assert.Equal(InstallStage.SucceededRebootRequired, initiated.Stage);
        Assert.Contains("started restarting", initiated.Message, StringComparison.Ordinal);
        Assert.Equal(InstallStage.SucceededRebootRequired, required.Stage);
        Assert.Equal("Installed. Restart your PC to finish.", required.Message);
    }

    [Fact]
    public async Task Installer_busy_1618_is_retried_after_a_wait()
    {
        var file = Downloaded("setup.exe");
        _runner.ExitCodes.Enqueue(1618);
        _runner.ExitCodes.Enqueue(1618);
        _runner.ExitCodes.Enqueue(0);

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.SilentExe, Arguments = "/s" }, file);

        Assert.Equal(InstallStage.Succeeded, result.Stage);
        Assert.Equal(3, _runner.Calls.Count);
        Assert.All(_runner.Calls, c => Assert.Equal(file, c.FileName));
        Assert.Equal([WindowsDriverInstaller.BusyRetryDelay, WindowsDriverInstaller.BusyRetryDelay], _waits);
    }

    [Fact]
    public async Task Installer_busy_1618_gives_up_after_the_last_retry()
    {
        for (var i = 0; i <= WindowsDriverInstaller.MaxBusyRetries + 1; i++)
        {
            _runner.ExitCodes.Enqueue(1618);
        }

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.DellUpdatePackage }, Downloaded("dup.exe"));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Equal(WindowsDriverInstaller.MaxBusyRetries + 1, _runner.Calls.Count);
        Assert.Contains("Another installation is already running", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unpacking_is_not_retried_on_1618()
    {
        _runner.ExitCodes.Enqueue(1618);
        var spec = new InstallSpec { Method = InstallMethod.LenovoPackage, ExtractCommand = "x.exe /EXTRACT", Arguments = "%PACKAGEPATH%\\setup.exe" };

        var result = await InstallAsync(spec, Downloaded("x.exe"));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Single(_runner.Calls);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task Hp_softpaq_install_exit_1641_means_installed()
    {
        var file = Downloaded("sp99999.exe");
        _runner.ExitCodes.Enqueue(0);
        _runner.ExitCodes.Enqueue(1641);
        _runner.OnRun = call =>
        {
            if (call.FileName == file)
            {
                File.WriteAllText(Path.Combine(call.Arguments[3], "setup.exe"), "x");
            }
        };

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.HpSoftPaq, Arguments = "setup.exe -s" }, file);

        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
    }

    [Fact]
    public async Task Nvidia_exit_1_means_installed_and_restart_needed()
    {
        // NVIDIA's driver installation guide: "1: Success, but reboot required".
        _runner.ExitCodes.Enqueue(1);
        var reboot = await InstallAsync(new InstallSpec { Method = InstallMethod.NvidiaSetup }, Downloaded("nvidia.exe"));
        _runner.ExitCodes.Enqueue(2);
        var failed = await InstallAsync(new InstallSpec { Method = InstallMethod.NvidiaSetup }, Downloaded("nvidia.exe"));

        Assert.Equal(InstallStage.SucceededRebootRequired, reboot.Stage);
        Assert.Equal(InstallStage.Failed, failed.Stage);
    }

    [Fact]
    public async Task Exit_1_still_fails_a_plain_silent_exe()
    {
        _runner.ExitCodes.Enqueue(1);

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.SilentExe }, Downloaded("setup.exe"));

        Assert.Equal(InstallStage.Failed, result.Stage);
    }

    [Fact]
    public async Task Dell_6_means_the_update_worked_and_the_pc_is_restarting()
    {
        _runner.ExitCodes.Enqueue(6);

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.DellUpdatePackage, RebootExitCodes = [2] }, Downloaded("dup.exe"));

        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
        Assert.Contains("started restarting", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hp_softpaq_is_extracted_then_its_silent_install_runs_through_cmd()
    {
        var file = Downloaded("sp99999.exe");
        _runner.OnRun = call =>
        {
            if (call.FileName == file)
            {
                // Simulate the SoftPaq unpacking itself into the -f folder.
                var dir = call.Arguments[3];
                File.WriteAllText(Path.Combine(dir, "setup.exe"), "x");
            }
        };

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.HpSoftPaq, Arguments = "\"setup.exe\" -s -overwrite -report %temp%" }, file);

        Assert.Equal(InstallStage.Succeeded, result.Stage);
        Assert.Equal(2, _runner.Calls.Count);
        var extractDir = Path.Combine(_work, "softpaq");
        Assert.Equal(["-e", "-s", "-f", extractDir], _runner.Calls[0].Arguments);

        var install = _runner.Calls[1];
        Assert.Equal(Path.Combine(Sys, "cmd.exe"), install.FileName);
        Assert.Equal("/d", install.Arguments[0]);
        Assert.Equal("/c", install.Arguments[1]);
        Assert.Equal(extractDir, install.WorkingDirectory);
        var script = File.ReadAllText(install.Arguments[2]);
        Assert.Contains("call \"setup.exe\" -s -overwrite -report %temp%", script, StringComparison.Ordinal);
        Assert.Contains($"cd /d \"{extractDir}\"", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hp_softpaq_extract_exit_1168_with_files_still_installs()
    {
        // Real HP SoftPaqs (e.g. sp142678) unpack fine but exit with 1168 in extract-only mode.
        var file = Downloaded("sp142678.exe");
        _runner.ExitCodes.Enqueue(1168);
        _runner.ExitCodes.Enqueue(0);
        _runner.OnRun = call =>
        {
            if (call.FileName == file)
            {
                File.WriteAllText(Path.Combine(call.Arguments[3], "InstallCmdWrapper.exe"), "x");
            }
        };

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.HpSoftPaq, Arguments = "\"InstallCmdWrapper.exe\"" }, file);

        Assert.Equal(InstallStage.Succeeded, result.Stage);
        Assert.Equal(2, _runner.Calls.Count);
    }

    [Fact]
    public async Task Hp_softpaq_with_missing_install_program_fails_clearly()
    {
        var file = Downloaded("sp99999.exe");
        _runner.OnRun = call => File.WriteAllText(Path.Combine(call.Arguments[3], "readme.txt"), "x");

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.HpSoftPaq, Arguments = "HPUP.exe" }, file);

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Contains("\"HPUP.exe\" was not found", result.Message, StringComparison.Ordinal);
        Assert.Single(_runner.Calls);
    }

    [Fact]
    public async Task Hp_softpaq_that_unpacks_nothing_fails()
    {
        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.HpSoftPaq, Arguments = "setup.exe /s" }, Downloaded("sp1.exe"));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Contains("could not be unpacked", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dell_runs_silently_with_a_log_and_maps_2_to_reboot()
    {
        var file = Downloaded("Network_Driver_XYZ.EXE");
        _runner.ExitCodes.Enqueue(2);

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.DellUpdatePackage }, file);

        Assert.Equal(["/s", "/l=" + Path.Combine(_work, "dell.log")], Assert.Single(_runner.Calls).Arguments);
        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
    }

    [Fact]
    public async Task Dell_other_codes_fail_with_the_log_location()
    {
        _runner.ExitCodes.Enqueue(5);

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.DellUpdatePackage }, Downloaded("dup.exe"));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Contains("does not apply to this PC", result.Message, StringComparison.Ordinal);
        Assert.Contains("dell.log", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lenovo_extracts_beside_the_download_then_runs_the_install_command()
    {
        var file = Downloaded("n1cx30w.exe");
        var spec = new InstallSpec
        {
            Method = InstallMethod.LenovoPackage,
            ExtractCommand = "n1cx30w.exe /VERYSILENT /DIR=%PACKAGEPATH% /EXTRACT=\"YES\"",
            Arguments = "%PACKAGEPATH%\\setup.exe -s",
        };

        var result = await InstallAsync(spec, file);

        Assert.Equal(InstallStage.Succeeded, result.Stage);
        var package = Path.Combine(_work, "package");
        var extract = _runner.Calls[0];
        Assert.Equal(file, extract.FileName);
        Assert.Equal(["/VERYSILENT", "/DIR=" + package, "/EXTRACT=YES"], extract.Arguments);

        var install = _runner.Calls[1];
        Assert.Equal(Path.Combine(Sys, "cmd.exe"), install.FileName);
        Assert.Contains($"call \"{package}\\setup.exe\" -s", File.ReadAllText(install.Arguments[2]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lenovo_failed_extract_stops_before_installing()
    {
        _runner.ExitCodes.Enqueue(1);
        var spec = new InstallSpec { Method = InstallMethod.LenovoPackage, ExtractCommand = "x.exe /EXTRACT", Arguments = "%PACKAGEPATH%\\setup.exe" };

        var result = await InstallAsync(spec, Downloaded("x.exe"));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Single(_runner.Calls);
    }

    [Fact]
    public async Task Lenovo_extract_command_with_a_full_path_still_runs_the_download()
    {
        var file = Downloaded("n1cx30w.exe");
        var elsewhere = Path.Combine(Sys, "cmd.exe");
        Assert.SkipUnless(File.Exists(elsewhere), "Needs a program that exists outside the download folder.");
        _runner.ExitCodes.Enqueue(1);
        var spec = new InstallSpec { Method = InstallMethod.LenovoPackage, ExtractCommand = $"\"{elsewhere}\" /EXTRACT", Arguments = "%PACKAGEPATH%\\setup.exe" };

        await InstallAsync(spec, file);

        Assert.Equal(file, Assert.Single(_runner.Calls).FileName);
    }

    [Fact]
    public async Task Nvidia_uses_the_silent_switches()
    {
        var file = Downloaded("581.57-desktop-win10-win11-64bit-international-dch-whql.exe");

        await InstallAsync(new InstallSpec { Method = InstallMethod.NvidiaSetup }, file);

        Assert.Equal(["-s", "-noreboot", "-noeula"], Assert.Single(_runner.Calls).Arguments);
    }

    [Fact]
    public async Task Inf_cab_is_expanded_then_installed_with_pnputil()
    {
        var file = Downloaded("driver.cab");
        _runner.OnRun = call =>
        {
            if (call.FileName.EndsWith("expand.exe", StringComparison.OrdinalIgnoreCase))
            {
                var sub = Directory.CreateDirectory(Path.Combine(call.Arguments[2], "x64"));
                File.WriteAllText(Path.Combine(sub.FullName, "igdlh64.inf"), "[Version]");
            }
        };
        _runner.ExitCodes.Enqueue(0);
        _runner.ExitCodes.Enqueue(3010);

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.InfCab }, file);

        var drivers = Path.Combine(_work, "drivers");
        Assert.Equal(Path.Combine(Sys, "expand.exe"), _runner.Calls[0].FileName);
        Assert.Equal([file, "-F:*", drivers], _runner.Calls[0].Arguments);
        Assert.Equal(Path.Combine(Sys, "pnputil.exe"), _runner.Calls[1].FileName);
        Assert.Equal(["/add-driver", Path.Combine(drivers, "*.inf"), "/subdirs", "/install"], _runner.Calls[1].Arguments);
        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
    }

    [Fact]
    public async Task Inf_cab_259_means_no_device_took_the_driver()
    {
        _runner.OnRun = call =>
        {
            if (call.FileName.EndsWith("expand.exe", StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(Path.Combine(call.Arguments[2], "a.inf"), "[Version]");
            }
        };
        _runner.ExitCodes.Enqueue(0);
        _runner.ExitCodes.Enqueue(259);

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.InfCab }, Downloaded("driver.cab"));

        Assert.Equal(InstallStage.Skipped, result.Stage);
        Assert.Equal(259, result.ExitCode);
    }

    [Fact]
    public async Task Inf_cab_without_inf_files_fails()
    {
        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.InfCab }, Downloaded("driver.cab"));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Contains(".inf", result.Message, StringComparison.Ordinal);
        Assert.Single(_runner.Calls);
    }

    [Fact]
    public async Task Open_url_opens_the_browser()
    {
        var url = new Uri("https://support.hp.com/drivers");

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.OpenUrl, Url = url }, null);

        Assert.Equal(InstallStage.OpenedInBrowser, result.Stage);
        Assert.True(result.Succeeded);
        Assert.Equal(url, Assert.Single(_opened));
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public async Task Open_url_refuses_non_web_links()
    {
        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.OpenUrl, Url = new Uri(@"file:///C:/Windows/System32/calc.exe") }, null);

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task Linux_command_fails_clearly()
    {
        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.LinuxCommand, Command = ["fwupdmgr", "update"] }, null);

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Contains("Linux", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_download_fails_clearly()
    {
        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.SilentExe }, Path.Combine(_root, "gone.exe"));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Contains("not downloaded", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timeout_is_reported_in_plain_english()
    {
        _runner.OnRun = _ => throw new TimeoutException();

        var result = await InstallAsync(new InstallSpec { Method = InstallMethod.SilentExe }, Downloaded("slow.exe"));

        Assert.Equal(InstallStage.Failed, result.Stage);
        Assert.Contains("45 minutes", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Batch_wrapper_preserves_quoting_and_exit_code_with_a_real_cmd()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs cmd.exe.");

        // Only runs a script this test writes itself, from a folder whose name has spaces.
        var dir = Directory.CreateDirectory(Path.Combine(_root, "Lenovo pkg (x86)")).FullName;
        var file = Path.Combine(dir, "tool.cmd");
        File.WriteAllText(file, "@echo off\r\necho [%~1] [%~2] [%CD%]> \"%~dp0args.txt\"\r\nexit /b 3010\r\n");
        var spec = new InstallSpec { Method = InstallMethod.LenovoPackage, Arguments = "%PACKAGEPATH%\\tool.cmd \"two words\" /x" };
        var installer = new WindowsDriverInstaller(new ProcessRunner(), NullAppLog.Instance);

        var result = await installer.InstallAsync(Offer(spec), file, _work, null, TestContext.Current.CancellationToken);

        Assert.Equal(InstallStage.SucceededRebootRequired, result.Stage);
        Assert.Equal($"[two words] [/x] [{dir}]", File.ReadAllText(Path.Combine(dir, "args.txt")).Trim());
    }

    private sealed record RunCall(string FileName, IReadOnlyList<string> Arguments, TimeSpan Timeout, string? WorkingDirectory);

    private sealed class FakeRunner : IProcessRunner
    {
        public List<RunCall> Calls { get; } = [];

        public Queue<int> ExitCodes { get; } = new();

        public Action<RunCall>? OnRun { get; set; }

        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null)
        {
            var call = new RunCall(fileName, [.. arguments], timeout, workingDirectory);
            Calls.Add(call);
            OnRun?.Invoke(call);
            return Task.FromResult(new ProcessResult(ExitCodes.TryDequeue(out var code) ? code : 0, "output", string.Empty));
        }
    }
}
