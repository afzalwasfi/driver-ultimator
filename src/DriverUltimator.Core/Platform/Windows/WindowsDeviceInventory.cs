using System.Runtime.Versioning;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>
/// Lists present, physical devices from Win32_PnPEntity, joined with their installed driver from
/// Win32_PnPSignedDriver. Software and virtual devices are filtered out (see <see cref="DeviceMapper.IsPhysical"/>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDeviceInventory(IAppLog log) : IDeviceInventory
{
    public Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken ct) => Task.Run(
        () =>
        {
            var entities = Wmi.Query(
                "SELECT DeviceID, Name, PNPClass, Manufacturer, HardwareID, CompatibleID, ConfigManagerErrorCode, Present FROM Win32_PnPEntity",
                o => new PnpEntityRow(
                    Wmi.String(o, "DeviceID"),
                    Wmi.String(o, "Name"),
                    Wmi.String(o, "PNPClass"),
                    Wmi.String(o, "Manufacturer"),
                    Wmi.Strings(o, "HardwareID"),
                    Wmi.Strings(o, "CompatibleID"),
                    Wmi.Value(o, "ConfigManagerErrorCode") is { } code ? Convert.ToInt32(code, System.Globalization.CultureInfo.InvariantCulture) : null,
                    Wmi.Value(o, "Present") as bool?),
                ct);

            var drivers = Wmi.Query(
                "SELECT DeviceID, DriverVersion, DriverDate, DriverProviderName, InfName FROM Win32_PnPSignedDriver",
                o => new SignedDriverRow(
                    Wmi.String(o, "DeviceID"),
                    Wmi.String(o, "DriverVersion"),
                    Wmi.String(o, "DriverDate"),
                    Wmi.String(o, "DriverProviderName"),
                    Wmi.String(o, "InfName")),
                ct);

            var devices = DeviceMapper.Map(entities, drivers);
            var missing = devices.Count(d => d.State == DeviceState.MissingDriver);
            var problems = devices.Count(d => d.State == DeviceState.Problem);
            var generic = devices.Count(d => d.UsesGenericDriver);
            log.Info($"Devices: {devices.Count} physical of {entities.Count} listed; {missing} missing a driver, {problems} with a problem, {generic} on a generic driver.");
            return (IReadOnlyList<DeviceInfo>)devices;
        },
        ct);
}
