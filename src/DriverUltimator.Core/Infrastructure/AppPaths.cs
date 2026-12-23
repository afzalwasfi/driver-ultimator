using System.Collections.Concurrent;

namespace DriverUltimator.Core.Infrastructure;

/// <summary>
/// Where the app keeps its logs, downloads and settings. On Windows everything lives in
/// %LOCALAPPDATA%\DriverUltimator. On Linux the XDG base directories are used: settings in
/// $XDG_CONFIG_HOME, logs in $XDG_STATE_HOME, catalogs and downloads in $XDG_CACHE_HOME.
/// A folder that can't be created or written to is replaced by one in the temporary folder,
/// so a read-only profile never stops the app from starting.
/// </summary>
public static class AppPaths
{
    private static readonly Lazy<AppPathLayout> Layout = new(() => AppPathLayout.Resolve(
        OperatingSystem.IsWindows(),
        Environment.GetEnvironmentVariable,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
        Path.GetTempPath(),
        Environment.UserName));

    private static readonly ConcurrentDictionary<string, string> Checked = new(StringComparer.Ordinal);

    public static string DataDirectory => Ensure(Layout.Value.DataDirectory, "data");

    public static string LogDirectory => Ensure(Layout.Value.LogDirectory, "logs");

    public static string DownloadDirectory => Ensure(Layout.Value.DownloadDirectory, "downloads");

    public static string CacheDirectory => Ensure(Layout.Value.CacheDirectory, "cache");

    public static string SettingsFile
    {
        get
        {
            var layout = Layout.Value;
            var folder = Ensure(Path.GetDirectoryName(layout.SettingsFile)!, "config");
            return MigrateSettings(Path.Combine(folder, Path.GetFileName(layout.SettingsFile)), layout.LegacySettingsFile);
        }
    }

    private static string Ensure(string path, string fallbackName)
    {
        if (Checked.TryGetValue(path, out var known))
        {
            TryCreate(known);
            return known;
        }

        var usable = EnsureWritable(path, Path.Combine(Layout.Value.FallbackRoot, fallbackName));
        Checked[path] = usable;
        return usable;
    }

    /// <summary>
    /// Creates <paramref name="preferred"/> and checks a file can be written in it; otherwise creates and
    /// returns <paramref name="fallback"/>. When neither works the preferred path is returned and callers
    /// see the error when they write.
    /// </summary>
    internal static string EnsureWritable(string preferred, string fallback)
    {
        if (IsWritable(preferred))
        {
            return preferred;
        }

        return IsWritable(fallback) ? fallback : preferred;
    }

    /// <summary>
    /// Settings used to sit in the data folder on Linux. Copies them to the new place once, or keeps using
    /// the old file when the copy fails.
    /// </summary>
    internal static string MigrateSettings(string settingsFile, string? legacySettingsFile)
    {
        if (legacySettingsFile is null || File.Exists(settingsFile) || !File.Exists(legacySettingsFile))
        {
            return settingsFile;
        }

        try
        {
            File.Copy(legacySettingsFile, settingsFile, overwrite: false);
            return settingsFile;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return File.Exists(settingsFile) ? settingsFile : legacySettingsFile;
        }
    }

    private static bool IsWritable(string directory)
    {
        if (!TryCreate(directory))
        {
            return false;
        }

        try
        {
            var probe = Path.Combine(directory, $".write-test-{Guid.NewGuid():N}");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool TryCreate(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>The app's folders for one OS and environment. Pure, so every rule can be tested on any OS.</summary>
internal sealed record AppPathLayout(
    string DataDirectory,
    string LogDirectory,
    string DownloadDirectory,
    string CacheDirectory,
    string SettingsFile,
    string? LegacySettingsFile,
    string FallbackRoot)
{
    private const string AppFolder = "DriverUltimator";

    public static AppPathLayout Resolve(bool isWindows, Func<string, string?> environment, string? localAppData, string? home, string tempDirectory, string? userName)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempDirectory);

        // Joined by hand so the Linux rules give Linux paths when tested on Windows too.
        string Join(params string[] parts) =>
            isWindows ? Path.Combine(parts) : string.Join('/', parts.Select((p, i) => i == 0 ? p.TrimEnd('/') : p.Trim('/')));
        bool IsAbsolute(string? path) =>
            !string.IsNullOrWhiteSpace(path) && (isWindows ? Path.IsPathFullyQualified(path) : path.StartsWith('/'));

        // Without a usable home the temporary folder is used, per user so two accounts never share it.
        var fallback = Join(tempDirectory, string.IsNullOrWhiteSpace(userName) ? AppFolder : $"{AppFolder}-{SafeName(userName)}");

        if (isWindows)
        {
            var root = IsAbsolute(localAppData) ? Join(localAppData!, AppFolder) : fallback;
            return new AppPathLayout(root, Join(root, "logs"), Join(root, "downloads"), Join(root, "cache"), Join(root, "settings.json"), null, fallback);
        }

        // An XDG variable counts only when it holds an absolute path, as the specification says;
        // otherwise its default under the home folder is used.
        string? Xdg(string variable, params string[] defaultUnderHome)
        {
            var value = environment(variable);
            if (IsAbsolute(value))
            {
                return Join(value!, AppFolder);
            }

            return IsAbsolute(home) ? Join([home!, .. defaultUnderHome, AppFolder]) : null;
        }

        var data = Xdg("XDG_DATA_HOME", ".local", "share") ?? fallback;
        var config = Xdg("XDG_CONFIG_HOME", ".config") ?? fallback;
        var state = Xdg("XDG_STATE_HOME", ".local", "state") ?? fallback;
        var cache = Xdg("XDG_CACHE_HOME", ".cache") ?? fallback;
        return new AppPathLayout(
            data,
            Join(state, "logs"),
            Join(cache, "downloads"),
            Join(cache, "catalogs"),
            Join(config, "settings.json"),
            Join(data, "settings.json"),
            fallback);
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' ? '_' : c)]);
    }
}
