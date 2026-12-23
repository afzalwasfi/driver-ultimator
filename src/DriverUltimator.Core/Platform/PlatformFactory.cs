using System.Net;
using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Platform;

public static class PlatformFactory
{
    /// <summary>
    /// Builds the services for this OS. With <paramref name="demo"/> (or the --demo argument)
    /// it returns sample data and never touches the system: used for screenshots and UI work.
    /// </summary>
    public static PlatformServices Create(IAppLog log, bool demo = false)
    {
        if (demo)
        {
            return DemoPlatform.Create(log);
        }

        var http = CreateHttpClient();
        if (OperatingSystem.IsWindows())
        {
            return WindowsPlatform.Create(http, log);
        }

        if (OperatingSystem.IsLinux())
        {
            return LinuxPlatform.Create(http, log);
        }

        throw new PlatformNotSupportedException("Driver Ultimator runs on Windows and Linux.");
    }

    public static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(20),
        };
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var version = typeof(PlatformFactory).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"DriverUltimator/{version} (+https://github.com/afzalwasfi/driver-ultimator)");
        return http;
    }
}
