using DriverUltimator.Core.Abstractions;

namespace DriverUltimator.Core.Platform;

/// <summary>Wires the Linux inventory, sources and installer. Filled in at integration.</summary>
internal static class LinuxPlatform
{
    public static PlatformServices Create(HttpClient http, IAppLog log)
    {
        _ = http;
        _ = log;
        throw new PlatformNotSupportedException("Linux support is not wired yet. Run with --demo.");
    }
}
