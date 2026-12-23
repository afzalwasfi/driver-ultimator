using System.Text.Json;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>What is known about full-disk encryption on this machine.</summary>
internal sealed record DiskEncryptionState(bool Encrypted, bool TpmUnlock);

/// <summary>
/// Detects LUKS disk encryption before a firmware update. Firmware updates change what the TPM
/// measures, so a disk that unlocks with the TPM can ask for its recovery key on the next start;
/// fwupdmgr's own warning about this is answered by its -y flag, so the app says it instead.
/// </summary>
internal static class DiskEncryption
{
    /// <summary>Status line shown before a firmware update runs on an encrypted machine.</summary>
    public const string Warning = "Disk encryption is on. Have your recovery passphrase or key ready before firmware updates.";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Reads <c>lsblk -J -o NAME,TYPE,FSTYPE</c> (NAME keeps the device tree) and /etc/crypttab.
    /// Never throws: when nothing can be read the disk is treated as not encrypted.
    /// </summary>
    public static async Task<DiskEncryptionState> DetectAsync(IProcessRunner runner, ILinuxFileSystem fs, ToolLocator tools, CancellationToken ct)
    {
        var crypttab = fs.ReadAllText("/etc/crypttab");
        var tpm = CrypttabUsesTpm(crypttab);

        ProcessResult? result;
        try
        {
            result = await runner.TryRunAsync(tools.Find("lsblk") ?? "lsblk", ["-J", "-o", "NAME,TYPE,FSTYPE"], Timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A hung lsblk (a stuck network or USB disk) must not stop the firmware update.
            result = null;
        }

        var encrypted = result is { ExitCode: 0 } && LsblkShowsEncryption(result.StandardOutput);

        // crypttab lists encrypted volumes opened at boot, which also covers a missing lsblk.
        encrypted |= CrypttabHasEntries(crypttab);
        return new DiskEncryptionState(encrypted, encrypted && tpm);
    }

    /// <summary>True when any block device is a LUKS container ("crypto_LUKS") or an opened dm-crypt mapping ("crypt").</summary>
    internal static bool LsblkShowsEncryption(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("blockdevices", out var devices)
                && AnyEncrypted(devices);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>True when a crypttab entry unlocks with the TPM (systemd's "tpm2-device=" option).</summary>
    internal static bool CrypttabUsesTpm(string? crypttab) =>
        Entries(crypttab).Any(l => l.Contains("tpm2-device", StringComparison.Ordinal));

    private static bool CrypttabHasEntries(string? crypttab) => Entries(crypttab).Any();

    private static IEnumerable<string> Entries(string? crypttab) =>
        string.IsNullOrEmpty(crypttab)
            ? []
            : ProcessRunnerExtensions.SplitLines(crypttab).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'));

    private static bool AnyEncrypted(JsonElement devices)
    {
        if (devices.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var device in devices.EnumerateArray())
        {
            if (device.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (Str(device, "fstype") == "crypto_LUKS" || Str(device, "type") == "crypt")
            {
                return true;
            }

            if (device.TryGetProperty("children", out var children) && AnyEncrypted(children))
            {
                return true;
            }
        }

        return false;
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
