using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Linux;

/// <summary>
/// Linux offers are installed by the package manager or fwupd, which verify their own signed
/// packages and firmware, so there is no separate file signature to check here.
/// </summary>
public sealed class LinuxSignatureVerifier : ISignatureVerifier
{
    public bool IsSupported => false;

    public SignatureResult Verify(string filePath, string? expectedSigner) => new(true, "package manager", null);
}
