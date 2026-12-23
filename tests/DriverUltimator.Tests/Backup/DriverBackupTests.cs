using System.ComponentModel;
using System.Runtime.Versioning;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Backup;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Tests.Backup;

/// <summary>Drives the backup against a fake pnputil that writes files like the real one; nothing is ever exported.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDriverBackupTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 23, 14, 5, 0);

    private const string EnglishList = """
        Microsoft PnP Utility

        Published Name:     oem6.inf
        Original Name:      dptf_acpi.inf
        Provider Name:      Intel
        Class Name:         System devices
        Driver Version:     12/12/2018 8.5.10103.7263

        Published Name:     oem48.inf
        Original Name:      dptf_acpi.inf
        Provider Name:      Intel
        Driver Version:     04/11/2022 8.7.10802.26924

        Published Name:     oem15.inf
        Original Name:      iigd_dch.inf
        Provider Name:      Intel Corporation
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "du backup tests " + Guid.NewGuid().ToString("N"));
    private readonly string _system;
    private readonly string _target;
    private readonly FakePnpUtil _pnputil = new();
    private readonly FakeElevation _elevation = new();
    private long? _free = 100L * 1024 * 1024 * 1024;

    public WindowsDriverBackupTests()
    {
        _system = Path.Combine(_root, "System32");
        _target = Path.Combine(_root, "Backups");
        Directory.CreateDirectory(_system);
        File.WriteAllBytes(Path.Combine(_system, "pnputil.exe"), [0x4D, 0x5A]);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private WindowsDriverBackup Backup(int build = 19045)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Windows backup is tested on Windows only.");
        return new(_pnputil, _elevation, NullAppLog.Instance, _system, build, () => Now, _ => _free);
    }

    private Task<DriverBackupResult> BackUpAsync(IReadOnlyList<string>? names = null, CancellationToken? ct = null) =>
        Backup().BackUpAsync(_target, names, null, ct ?? TestContext.Current.CancellationToken);

    private string Expected(string name = "Driver backup 2026-12-23 1405") => Path.Combine(_target, name);

    [Fact]
    public async Task Exporting_everything_counts_the_packages_pnputil_wrote()
    {
        _pnputil.List = EnglishList;
        _pnputil.ExportAll = folder =>
        {
            WritePackage(folder, "dptf_acpi.inf_amd64_1111", "dptf_acpi.inf");
            WritePackage(folder, "dptf_acpi.inf_amd64_2222", "dptf_acpi.inf");
            WritePackage(folder, "iigd_dch.inf_amd64_3333", "iigd_dch.inf");
            return 0;
        };

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.Succeeded, result.Outcome);
        Assert.Equal(3, result.ExportedCount);
        Assert.Equal(Expected(), result.Folder);
        Assert.Empty(result.Failures);
        Assert.StartsWith("Backed up 3 drivers to " + Expected(), result.Message, StringComparison.Ordinal);
        Assert.Equal(
            [["/enum-drivers"], ["/export-driver", "*", Expected()]],
            _pnputil.Calls.Select(c => c.Arguments.ToArray()));
        Assert.All(_pnputil.Calls, c => Assert.Equal(Path.Combine(_system, "pnputil.exe"), c.FileName));
    }

    [Fact]
    public async Task A_package_missing_after_export_is_listed_by_its_published_name()
    {
        _pnputil.List = EnglishList;
        _pnputil.ExportAll = folder =>
        {
            WritePackage(folder, "dptf_acpi.inf_amd64_1111", "dptf_acpi.inf");
            WritePackage(folder, "iigd_dch.inf_amd64_3333", "iigd_dch.inf");
            return 0;
        };

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.PartlySucceeded, result.Outcome);
        Assert.Equal(2, result.ExportedCount);
        var failure = Assert.Single(result.Failures);
        Assert.Equal("oem48.inf", failure.Driver);
        Assert.Contains("1 could not be saved", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_driver_list_is_read_without_relying_on_English_labels()
    {
        const string german = """
            Microsoft-PnP-Dienstprogramm

            Veröffentlichter Name:  oem3.inf
            Ursprünglicher Name:    rt640x64.inf
            Anbietername:           Realtek

            Veröffentlichter Name:  OEM12.INF
            Ursprünglicher Name:    nvhda.inf
            """;

        _pnputil.List = german;
        _pnputil.ExportAll = folder =>
        {
            WritePackage(folder, "rt640x64.inf_amd64_aaaa", "rt640x64.inf");
            WritePackage(folder, "nvhda.inf_amd64_bbbb", "NVHDA.INF");
            return 0;
        };

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.Succeeded, result.Outcome);
        Assert.Equal(2, result.ExportedCount);
    }

    [Fact]
    public async Task A_PC_with_only_Windows_drivers_has_nothing_to_back_up_and_keeps_no_folder()
    {
        _pnputil.List = "Microsoft PnP Utility\r\n\r\n";

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.NothingToBackUp, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.Null(result.Folder);
        Assert.False(Directory.Exists(Expected()));
        Assert.Single(_pnputil.Calls);
    }

    [Fact]
    public async Task When_the_list_fails_the_packages_on_disk_are_counted()
    {
        _pnputil.ListExitCode = 1;
        _pnputil.ExportAll = folder =>
        {
            WritePackage(folder, "a.inf_amd64_1", "a.inf");
            WritePackage(folder, "b.inf_amd64_2", "b.inf");
            return 0;
        };

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.Succeeded, result.Outcome);
        Assert.Equal(2, result.ExportedCount);
    }

    [Fact]
    public async Task Only_the_named_third_party_drivers_are_exported_each_into_its_own_folder()
    {
        _pnputil.ExportOne = (name, folder) =>
        {
            WritePackage(folder, ".", name == "oem42.inf" ? "nvlddmkm.inf" : "netwtw10.inf");
            return 0;
        };

        var result = await BackUpAsync(["OEM42.inf", "machine.inf", "oem7.inf", "oem42.inf"]);

        Assert.Equal(DriverBackupOutcome.Succeeded, result.Outcome);
        Assert.Equal(2, result.ExportedCount);
        Assert.Equal(
            [["/export-driver", "oem42.inf", Path.Combine(Expected(), "oem42")], ["/export-driver", "oem7.inf", Path.Combine(Expected(), "oem7")]],
            _pnputil.Calls.Select(c => c.Arguments.ToArray()));
        Assert.True(File.Exists(Path.Combine(Expected(), "oem42", "nvlddmkm.inf")));
    }

    [Fact]
    public async Task A_driver_pnputil_fails_on_is_reported_and_its_folder_removed()
    {
        _pnputil.ExportOne = (name, folder) =>
        {
            if (name == "oem9.inf")
            {
                File.WriteAllText(Path.Combine(folder, "partial.sys"), "x");
                return 2;
            }

            WritePackage(folder, ".", "good.inf");
            return 0;
        };

        var result = await BackUpAsync(["oem1.inf", "oem9.inf"]);

        Assert.Equal(DriverBackupOutcome.PartlySucceeded, result.Outcome);
        Assert.Equal(1, result.ExportedCount);
        var failure = Assert.Single(result.Failures);
        Assert.Equal("oem9.inf", failure.Driver);
        Assert.Contains("driver store", failure.Reason, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Expected(), "oem9")));
    }

    [Fact]
    public async Task Success_needs_files_on_disk_not_just_a_zero_exit_code()
    {
        _pnputil.ExportOne = (_, _) => 0;

        var result = await BackUpAsync(["oem1.inf"]);

        Assert.Equal(DriverBackupOutcome.Failed, result.Outcome);
        Assert.Equal(0, result.ExportedCount);
        Assert.Null(result.Folder);
        Assert.Contains("saved no driver files", result.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Expected()));
    }

    [Fact]
    public async Task Drivers_that_all_came_with_Windows_need_no_backup()
    {
        var result = await BackUpAsync(["machine.inf", "display.inf"]);

        Assert.Equal(DriverBackupOutcome.NothingToBackUp, result.Outcome);
        Assert.Empty(_pnputil.Calls);
        Assert.False(Directory.Exists(_target));
    }

    [Fact]
    public async Task Without_administrator_rights_nothing_runs()
    {
        _elevation.IsElevated = false;

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.NeedsAdministrator, result.Outcome);
        Assert.Contains("administrator", result.Message, StringComparison.Ordinal);
        Assert.Empty(_pnputil.Calls);
        Assert.False(Directory.Exists(_target));
    }

    [Fact]
    public async Task A_missing_pnputil_is_reported_before_anything_is_created()
    {
        File.Delete(Path.Combine(_system, "pnputil.exe"));

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.Failed, result.Outcome);
        Assert.Contains("pnputil was not found", result.Message, StringComparison.Ordinal);
        Assert.Empty(_pnputil.Calls);
        Assert.False(Directory.Exists(_target));
    }

    [Fact]
    public async Task Pnputil_failing_to_start_is_reported_as_missing_and_the_folder_removed()
    {
        _pnputil.StartError = new Win32Exception(2);

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.Failed, result.Outcome);
        Assert.Contains("pnputil was not found", result.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Expected()));
    }

    [Fact]
    public async Task Windows_before_1607_is_not_supported()
    {
        var backup = Backup(build: 10586);

        var result = await backup.BackUpAsync(_target, null, null, TestContext.Current.CancellationToken);

        Assert.False(backup.IsSupported);
        Assert.Equal(DriverBackupOutcome.NotSupported, result.Outcome);
        Assert.Contains("1607", result.Message, StringComparison.Ordinal);
        Assert.Empty(_pnputil.Calls);
    }

    [Fact]
    public async Task Cancelling_stops_the_export_and_removes_the_unfinished_folder()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _pnputil.List = EnglishList;
        _pnputil.ExportAll = folder =>
        {
            WritePackage(folder, "dptf_acpi.inf_amd64_1111", "dptf_acpi.inf");
            cts.Cancel();
            return 0;
        };

        var result = await BackUpAsync(ct: cts.Token);

        Assert.Equal(DriverBackupOutcome.Cancelled, result.Outcome);
        Assert.Null(result.Folder);
        Assert.False(Directory.Exists(Expected()));
    }

    [Fact]
    public async Task A_full_disk_stops_after_the_first_failure_and_marks_the_rest()
    {
        _pnputil.ExportOne = (_, _) => 112;

        var result = await BackUpAsync(["oem1.inf", "oem2.inf", "oem3.inf"]);

        Assert.Equal(DriverBackupOutcome.Failed, result.Outcome);
        Assert.Single(_pnputil.Calls);
        Assert.Equal(["oem1.inf", "oem2.inf", "oem3.inf"], result.Failures.Select(f => f.Driver));
        Assert.Contains("drive is full", result.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Expected()));
    }

    [Fact]
    public async Task A_full_disk_during_a_full_export_keeps_what_was_saved()
    {
        _pnputil.List = EnglishList;
        _pnputil.ExportAll = folder =>
        {
            WritePackage(folder, "dptf_acpi.inf_amd64_1111", "dptf_acpi.inf");
            return unchecked((int)0x80070070);
        };

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.PartlySucceeded, result.Outcome);
        Assert.Equal(1, result.ExportedCount);
        Assert.Equal(2, result.Failures.Count);
        Assert.Contains("drive is full", result.Message, StringComparison.Ordinal);
        Assert.True(Directory.Exists(Expected()));
    }

    [Fact]
    public async Task Too_little_free_space_is_refused_up_front()
    {
        _free = 20L * 1024 * 1024;

        var result = await BackUpAsync();

        Assert.Equal(DriverBackupOutcome.Failed, result.Outcome);
        Assert.Contains("free up some space", result.Message, StringComparison.Ordinal);
        Assert.Empty(_pnputil.Calls);
        Assert.False(Directory.Exists(_target));
    }

    [Fact]
    public async Task A_folder_too_deep_for_pnputil_is_refused_up_front()
    {
        var deep = Path.Combine(_root, new string('d', 120));

        var result = await Backup().BackUpAsync(deep, null, null, TestContext.Current.CancellationToken);

        Assert.Equal(DriverBackupOutcome.Failed, result.Outcome);
        Assert.Contains("too long", result.Message, StringComparison.Ordinal);
        Assert.Empty(_pnputil.Calls);
        Assert.False(Directory.Exists(deep));
    }

    [Fact]
    public async Task A_second_backup_in_the_same_minute_gets_its_own_folder()
    {
        Directory.CreateDirectory(Expected());
        _pnputil.ExportOne = (_, folder) =>
        {
            WritePackage(folder, ".", "a.inf");
            return 0;
        };

        var result = await BackUpAsync(["oem1.inf"]);

        Assert.Equal(Expected("Driver backup 2026-12-23 1405 (2)"), result.Folder);
    }

    [Fact]
    public void Third_party_driver_names_come_from_the_devices_once_each()
    {
        DeviceInfo[] devices =
        [
            new() { InstanceId = "a", Name = "a", DriverName = "oem42.inf" },
            new() { InstanceId = "b", Name = "b", DriverName = "OEM42.INF" },
            new() { InstanceId = "c", Name = "c", DriverName = "machine.inf" },
            new() { InstanceId = "d", Name = "d" },
            new() { InstanceId = "e", Name = "e", DriverName = "oem7.inf" },
        ];

        Assert.Equal(["oem42.inf", "oem7.inf"], WindowsDriverBackup.ThirdPartyDriverNames(devices));
    }

    [Fact]
    public void The_folder_name_uses_the_date_and_time_in_every_culture() =>
        Assert.Equal("Driver backup 2026-12-23 1405", WindowsDriverBackup.FolderName(Now));

    private static void WritePackage(string folder, string subfolder, string infName)
    {
        var dir = Path.Combine(folder, subfolder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, infName), "[Version]");
        File.WriteAllText(Path.Combine(dir, Path.ChangeExtension(infName, ".sys")), "driver");
    }

    /// <summary>Answers pnputil commands the way the real tool behaves, writing files into the target folder.</summary>
    private sealed class FakePnpUtil : IProcessRunner
    {
        public List<(string FileName, IReadOnlyList<string> Arguments)> Calls { get; } = [];

        public string List { get; set; } = string.Empty;

        public int ListExitCode { get; set; }

        public Func<string, int> ExportAll { get; set; } = _ => 0;

        public Func<string, string, int> ExportOne { get; set; } = (_, _) => 0;

        public Exception? StartError { get; set; }

        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add((fileName, arguments));
            if (StartError is not null)
            {
                throw StartError;
            }

            var result = arguments switch
            {
                ["/enum-drivers"] => new ProcessResult(ListExitCode, List, string.Empty),
                ["/export-driver", "*", var folder] => new ProcessResult(ExportAll(folder), "localized text", string.Empty),
                ["/export-driver", var name, var folder] => new ProcessResult(ExportOne(name, folder), "localized text", string.Empty),
                _ => throw new InvalidOperationException("Unexpected pnputil command: " + string.Join(' ', arguments)),
            };

            // The real runner kills the process and throws when the token fires while it runs.
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(result);
        }
    }

    private sealed class FakeElevation : IElevation
    {
        public bool IsElevated { get; set; } = true;

        public bool CanInstall => IsElevated;

        public bool TryRelaunchElevated(IReadOnlyList<string> arguments) => false;
    }
}

public sealed class LinuxDriverBackupTests
{
    [Fact]
    public async Task Linux_says_plainly_that_drivers_cannot_be_exported()
    {
        var backup = new LinuxDriverBackup();

        var result = await backup.BackUpAsync("/home/me", null, null, TestContext.Current.CancellationToken);

        Assert.False(backup.IsSupported);
        Assert.Equal(DriverBackupOutcome.NotSupported, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Equal(0, result.ExportedCount);
        Assert.Null(result.Folder);
        Assert.Contains("Timeshift", result.Message, StringComparison.Ordinal);
    }
}
