using System.Text;
using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Infrastructure;

public class FileAppLogTests
{
    [Fact]
    public void Writing_to_a_read_only_log_file_never_throws()
    {
        using var dir = new TempDir();
        var log = new FileAppLog(dir.Path);
        log.Info("first");
        File.SetAttributes(log.FilePath, FileAttributes.ReadOnly);
        try
        {
            var lines = new List<string>();
            log.LineWritten += lines.Add;

            log.Info("second");

            Assert.Single(lines);
        }
        finally
        {
            File.SetAttributes(log.FilePath, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Lines_are_kept_while_another_process_has_the_log_open()
    {
        using var dir = new TempDir();
        var log = new FileAppLog(dir.Path);
        log.Info("first");

        // A second copy of the app (the elevated relaunch) appends to the same file.
        using (new FileStream(log.FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            log.Info("second");
        }

        var text = File.ReadAllText(log.FilePath);
        Assert.Contains("first", text, StringComparison.Ordinal);
        Assert.Contains("second", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_user_profile_folder_is_not_written_to_the_log()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.SkipWhen(string.IsNullOrEmpty(profile), "No user profile folder.");
        using var dir = new TempDir();
        var log = new FileAppLog(dir.Path);
        var file = Path.Combine(profile, "AppData", "Local", "DriverUltimator", "downloads", "sp1.exe");
        string? shown = null;
        log.LineWritten += l => shown = l;

        log.Error($"Could not open {file}", new UnauthorizedAccessException($"Access to the path '{file}' is denied."));

        var text = File.ReadAllText(log.FilePath);
        Assert.DoesNotContain(profile, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Path.Combine("DriverUltimator", "downloads", "sp1.exe"), text, StringComparison.Ordinal);
        Assert.DoesNotContain(profile, shown!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Logs_older_than_two_weeks_are_deleted()
    {
        using var dir = new TempDir();
        var old = Path.Combine(dir.Path, "driver-ultimator-2020-01-01.log");
        var recent = Path.Combine(dir.Path, $"driver-ultimator-{DateTime.Now.AddDays(-2):yyyy-MM-dd}.log");
        var unrelated = Path.Combine(dir.Path, "notes.txt");
        File.WriteAllText(old, "old");
        File.WriteAllText(recent, "recent");
        File.WriteAllText(unrelated, "keep");
        File.SetLastWriteTime(old, new DateTime(2020, 1, 1, 12, 0, 0, DateTimeKind.Local));
        File.SetLastWriteTime(unrelated, new DateTime(2020, 1, 1, 12, 0, 0, DateTimeKind.Local));

        new FileAppLog(dir.Path).Info("hello");

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public async Task Lines_written_from_many_threads_are_all_kept_whole()
    {
        using var dir = new TempDir();
        var log = new FileAppLog(dir.Path);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                log.Info($"thread {t} line {i} end");
            }
        }, TestContext.Current.CancellationToken)));

        var lines = File.ReadAllLines(log.FilePath, Encoding.UTF8);
        Assert.Equal(1600, lines.Length);
        Assert.All(lines, l => Assert.EndsWith(" end", l, StringComparison.Ordinal));
    }

    [Fact]
    public void A_day_that_outgrows_the_size_cap_rolls_over_to_one_older_file()
    {
        using var dir = new TempDir();
        var clock = new UtcClock(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        var log = new FileAppLog(dir.Path, clock, maxFileBytes: 4096, retainDays: 14, maxTotalBytes: 1 << 20, profileDirectory: null, userName: null);

        for (var i = 0; i < 500; i++)
        {
            log.Info($"line {i} " + new string('x', 40));
        }

        var files = Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["driver-ultimator-2026-12-23.1.log", "driver-ultimator-2026-12-23.log"], files);
        Assert.All(Directory.GetFiles(dir.Path), f => Assert.True(new FileInfo(f).Length <= 4096, $"{f} is {new FileInfo(f).Length} bytes."));
        Assert.EndsWith("line 499 " + new string('x', 40), File.ReadAllLines(log.FilePath)[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Writing_after_midnight_starts_the_next_days_file()
    {
        using var dir = new TempDir();
        var clock = new UtcClock(new DateTimeOffset(2026, 12, 23, 23, 59, 0, TimeSpan.Zero));
        var log = new FileAppLog(dir.Path, clock, FileAppLog.DefaultMaxFileBytes, FileAppLog.DefaultRetainDays, FileAppLog.DefaultMaxTotalBytes, null, null);
        log.Info("before");

        clock.Now = clock.Now.AddMinutes(2);
        log.Info("after");

        Assert.EndsWith("driver-ultimator-2026-12-24.log", log.FilePath, StringComparison.Ordinal);
        Assert.Contains("after", File.ReadAllText(log.FilePath), StringComparison.Ordinal);
        Assert.DoesNotContain("after", File.ReadAllText(Path.Combine(dir.Path, "driver-ultimator-2026-12-23.log")), StringComparison.Ordinal);
    }

    [Fact]
    public void Old_logs_beyond_the_total_size_are_deleted_oldest_first()
    {
        using var dir = new TempDir();
        for (var day = 1; day <= 5; day++)
        {
            var file = Path.Combine(dir.Path, $"driver-ultimator-2026-12-{17 + day:00}.log");
            File.WriteAllText(file, new string('x', 3000));
            File.SetLastWriteTimeUtc(file, new DateTime(2026, 12, 17 + day, 12, 0, 0, DateTimeKind.Utc));
        }

        var clock = new UtcClock(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        _ = new FileAppLog(dir.Path, clock, 4096, 14, maxTotalBytes: 7000, null, null);

        var left = Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["driver-ultimator-2026-12-21.log", "driver-ultimator-2026-12-22.log"], left);
    }

    [Fact]
    public void A_log_folder_that_cannot_be_created_does_not_stop_the_app()
    {
        using var dir = new TempDir();
        var blocker = Path.Combine(dir.Path, "file");
        File.WriteAllText(blocker, "a file where the folder should be");
        var lines = new List<string>();

        var log = new FileAppLog(Path.Combine(blocker, "logs"));
        log.LineWritten += lines.Add;
        log.Warn("still shown");

        Assert.Single(lines);
    }

    [Theory]
    [InlineData(@"C:\Users\Alice\Downloads\sp1.exe", @"%USERPROFILE%\Downloads\sp1.exe")]
    [InlineData(@"c:\users\alice\Downloads", @"%USERPROFILE%\Downloads")]
    [InlineData("C:/Users/Alice/AppData/x.log", "%USERPROFILE%/AppData/x.log")]
    [InlineData(@"{""path"":""C:\\Users\\Alice\\x""}", @"{""path"":""%USERPROFILE%\\x""}")]
    [InlineData(@"C:\Users\Alicewood\x", @"C:\Users\Alicewood\x")]
    [InlineData(@"D:\Backups\Alice\drivers", @"D:\Backups\%USERNAME%\drivers")]
    [InlineData(@"D:\Backups\Alice", @"D:\Backups\%USERNAME%")]
    [InlineData("Alice started a scan", "Alice started a scan")]
    public void Windows_profile_folder_and_account_name_are_replaced(string text, string expected)
    {
        // The rules are built from Windows path semantics (case-insensitive, either slash), so check them on Windows.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows path rules are tested on Windows.");
        var rules = FileAppLog.RedactionRules(@"C:\Users\Alice", "Alice", windows: true);

        var result = rules.Aggregate(text, (t, r) => r.Pattern.Replace(t, r.Replacement));

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("/home/alice/.cache/DriverUltimator/x.cab", "~/.cache/DriverUltimator/x.cab")]
    [InlineData("/home/alicewood/x", "/home/alicewood/x")]
    [InlineData("/media/alice/usb/driver.bin", "/media/$USER/usb/driver.bin")]
    [InlineData("/home/Alice/x", "/home/Alice/x")]
    public void Linux_home_folder_and_account_name_are_replaced(string text, string expected)
    {
        var rules = FileAppLog.RedactionRules("/home/alice", "alice", windows: false);

        var result = rules.Aggregate(text, (t, r) => r.Pattern.Replace(t, r.Replacement));

        Assert.Equal(expected, result);
    }

    private sealed class UtcClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
