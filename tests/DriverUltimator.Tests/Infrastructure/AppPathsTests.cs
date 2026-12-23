using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Infrastructure;

public class AppPathsTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] values) =>
        name => values.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void Windows_keeps_everything_in_local_app_data()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Uses Windows paths.");
        var layout = AppPathLayout.Resolve(true, Env(), @"C:\Users\Alice\AppData\Local", @"C:\Users\Alice", @"C:\Users\Alice\AppData\Local\Temp\", "Alice");

        Assert.Equal(@"C:\Users\Alice\AppData\Local\DriverUltimator", layout.DataDirectory);
        Assert.Equal(@"C:\Users\Alice\AppData\Local\DriverUltimator\logs", layout.LogDirectory);
        Assert.Equal(@"C:\Users\Alice\AppData\Local\DriverUltimator\downloads", layout.DownloadDirectory);
        Assert.Equal(@"C:\Users\Alice\AppData\Local\DriverUltimator\cache", layout.CacheDirectory);
        Assert.Equal(@"C:\Users\Alice\AppData\Local\DriverUltimator\settings.json", layout.SettingsFile);
        Assert.Null(layout.LegacySettingsFile);
    }

    [Fact]
    public void Linux_uses_the_xdg_defaults_under_home()
    {
        var layout = AppPathLayout.Resolve(false, Env(), "/home/alice/.local/share", "/home/alice", "/tmp/", "alice");

        Assert.Equal("/home/alice/.local/share/DriverUltimator", layout.DataDirectory);
        Assert.Equal("/home/alice/.local/state/DriverUltimator/logs", layout.LogDirectory);
        Assert.Equal("/home/alice/.cache/DriverUltimator/downloads", layout.DownloadDirectory);
        Assert.Equal("/home/alice/.cache/DriverUltimator/catalogs", layout.CacheDirectory);
        Assert.Equal("/home/alice/.config/DriverUltimator/settings.json", layout.SettingsFile);
        Assert.Equal("/home/alice/.local/share/DriverUltimator/settings.json", layout.LegacySettingsFile);
    }

    [Fact]
    public void Linux_follows_absolute_xdg_variables_and_ignores_relative_ones()
    {
        var env = Env(("XDG_CONFIG_HOME", "/cfg"), ("XDG_CACHE_HOME", "/var/cache/alice/"), ("XDG_STATE_HOME", "relative/state"), ("XDG_DATA_HOME", ""));

        var layout = AppPathLayout.Resolve(false, env, null, "/home/alice", "/tmp", "alice");

        Assert.Equal("/cfg/DriverUltimator/settings.json", layout.SettingsFile);
        Assert.Equal("/var/cache/alice/DriverUltimator/catalogs", layout.CacheDirectory);
        Assert.Equal("/home/alice/.local/state/DriverUltimator/logs", layout.LogDirectory);
        Assert.Equal("/home/alice/.local/share/DriverUltimator", layout.DataDirectory);
    }

    [Fact]
    public void Without_a_home_folder_the_temporary_folder_is_used_instead_of_the_working_folder()
    {
        var layout = AppPathLayout.Resolve(false, Env(), string.Empty, string.Empty, "/tmp/", "svc");

        Assert.Equal("/tmp/DriverUltimator-svc", layout.DataDirectory);
        Assert.Equal("/tmp/DriverUltimator-svc/logs", layout.LogDirectory);
        Assert.Equal("/tmp/DriverUltimator-svc/settings.json", layout.SettingsFile);
        Assert.All([layout.DataDirectory, layout.LogDirectory, layout.CacheDirectory, layout.DownloadDirectory, layout.SettingsFile], p => Assert.StartsWith("/", p, StringComparison.Ordinal));
    }

    [Fact]
    public void A_folder_that_cannot_be_created_is_replaced_by_the_fallback()
    {
        using var dir = new TempDir();
        var blocker = Path.Combine(dir.Path, "file");
        File.WriteAllText(blocker, "a file where the folder should be");
        var fallback = Path.Combine(dir.Path, "fallback");

        var chosen = AppPaths.EnsureWritable(Path.Combine(blocker, "logs"), fallback);

        Assert.Equal(fallback, chosen);
        Assert.True(Directory.Exists(fallback));
        Assert.Empty(Directory.GetFileSystemEntries(fallback));
    }

    [Fact]
    public void A_writable_folder_is_kept_and_left_empty()
    {
        using var dir = new TempDir();
        var preferred = Path.Combine(dir.Path, "logs");

        Assert.Equal(preferred, AppPaths.EnsureWritable(preferred, Path.Combine(dir.Path, "fallback")));
        Assert.Empty(Directory.GetFileSystemEntries(preferred));
    }

    [Fact]
    public void Settings_in_the_old_place_are_copied_to_the_new_one_once()
    {
        using var dir = new TempDir();
        var legacy = Path.Combine(dir.Path, "settings-old.json");
        var current = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(legacy, "{\"theme\":\"dark\"}");

        Assert.Equal(current, AppPaths.MigrateSettings(current, legacy));
        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(current));

        File.WriteAllText(current, "{\"theme\":\"light\"}");
        Assert.Equal(current, AppPaths.MigrateSettings(current, legacy));
        Assert.Equal("{\"theme\":\"light\"}", File.ReadAllText(current));
    }
}
