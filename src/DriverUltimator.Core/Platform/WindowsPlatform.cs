using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Platform;

/// <summary>Wires the Windows inventory, sources and installer. Filled in at integration.</summary>
internal static class WindowsPlatform
{
    public static PlatformServices Create(HttpClient http, IAppLog log)
    {
        _ = http;
        _ = log;
        throw new PlatformNotSupportedException("Windows support is not wired yet. Run with --demo.");
    }
}
