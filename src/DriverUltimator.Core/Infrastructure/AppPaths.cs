namespace DriverUltimator.Core.Infrastructure;

/// <summary>Where the app keeps its logs, downloads and settings.</summary>
public static class AppPaths
{
    public static string DataDirectory { get; } = Ensure(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "DriverUltimator"));

    public static string LogDirectory => Ensure(Path.Combine(DataDirectory, "logs"));

    public static string DownloadDirectory => Ensure(Path.Combine(DataDirectory, "downloads"));

    public static string CacheDirectory => Ensure(Path.Combine(DataDirectory, "cache"));

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    private static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
