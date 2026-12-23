using System.Management;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Platform.Windows;

namespace DriverUltimator.Tests.Platform.Windows;

public class ElevationAndRestorePointTests
{
    [Fact]
    public void Relaunch_passes_arguments_quoted()
    {
        var (file, args) = RelaunchCommand.Build(@"C:\Program Files\Driver Ultimator\DriverUltimator.exe", @"C:\Program Files\Driver Ultimator\DriverUltimator.dll", ["--install", @"C:\My Files\plan.json"]);

        Assert.Equal(@"C:\Program Files\Driver Ultimator\DriverUltimator.exe", file);
        Assert.Equal("--install \"C:\\My Files\\plan.json\"", args);
    }

    [Fact]
    public void Relaunch_under_dotnet_host_passes_the_app_dll_first()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Uses Windows paths.");
        var (file, args) = RelaunchCommand.Build(@"C:\Program Files\dotnet\dotnet.exe", @"C:\src\app\bin\Driver Ultimator.dll", ["--scan"]);

        Assert.Equal(@"C:\Program Files\dotnet\dotnet.exe", file);
        Assert.Equal("\"C:\\src\\app\\bin\\Driver Ultimator.dll\" --scan", args);
    }

    [Fact]
    public void Elevation_matches_the_current_token()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var elevation = new WindowsElevation(new ListLog());
        Assert.Equal(elevation.IsElevated, elevation.CanInstall);
        Assert.Equal(WindowsElevation.IsProcessElevated(), elevation.IsElevated);
    }

    [Fact]
    public async Task Restore_point_is_refused_cleanly_when_not_elevated()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Never create a real restore point from tests: only run when this process is not an administrator.
        Assert.SkipWhen(WindowsElevation.IsProcessElevated(), "Running elevated; skipped so tests never create a restore point.");

        var log = new ListLog();
        var created = await new WindowsRestorePointService(log).CreateAsync("Driver Ultimator test", TestContext.Current.CancellationToken);

        Assert.False(created);
        Assert.Contains(log.Warnings, w => w.Contains("not running as administrator", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1058u, "System Protection is turned off")]
    [InlineData(0x80070422u, "System Protection is turned off")]
    [InlineData(5u, "not running as administrator")]
    [InlineData(0x80070070u, "out of space")]
    [InlineData(0x8004230Fu, "0x8004230F")]
    public void Restore_point_errors_are_explained(uint code, string expected)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(expected, RestorePointMessages.ForReturnValue(code), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Restore_point_wmi_errors_are_explained()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Contains("not available on this edition", RestorePointMessages.ForManagementStatus(ManagementStatus.InvalidClass, "Invalid class"), StringComparison.Ordinal);
        Assert.Contains("not running as administrator", RestorePointMessages.ForManagementStatus(ManagementStatus.AccessDenied, "Access denied"), StringComparison.Ordinal);
    }

    [Fact]
    public void Skipped_message_mentions_the_24_hour_limit()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("24 hours", RestorePointMessages.Skipped(new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Local)), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("20261223101500.000000+000", true)]
    [InlineData("garbage", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_malformed_restore_point_time_is_ignored_not_thrown(string? cim, bool parsed)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(parsed, RestorePointMessages.ParseCreationTime(cim) is not null);
        }
    }

    private sealed class ListLog : IAppLog
    {
        public List<string> Warnings { get; } = [];

        public void Info(string message)
        {
        }

        public void Warn(string message) => Warnings.Add(message);

        public void Error(string message, Exception? exception = null) => Warnings.Add(message);
    }
}
