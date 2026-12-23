using DriverUltimator.Core.Infrastructure;
using DriverUltimator.Core.Platform.Windows;

namespace DriverUltimator.Tests.Platform.Windows;

public sealed class WindowsSignatureVerifierTests : IDisposable
{
    /// <summary>
    /// Path to a real Git for Windows installer (signed by Johannes Schindelin), taken from the DU_SIGNED_SAMPLE
    /// environment variable. The live tests skip when it is not set or the file is absent, e.g. on CI.
    /// </summary>
    private static readonly string? SignedSample = Environment.GetEnvironmentVariable("DU_SIGNED_SAMPLE");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "du-sig-tests-" + Guid.NewGuid().ToString("N"));

    public WindowsSignatureVerifierTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string RequireSample()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Authenticode checks run on Windows only.");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(SignedSample), "Set DU_SIGNED_SAMPLE to the path of a Git for Windows installer to run this test.");
        Assert.SkipUnless(File.Exists(SignedSample), $"Signed sample not found at {SignedSample}.");
        return SignedSample!;
    }

    [Fact]
    public void Signed_installer_is_valid_with_the_right_signer()
    {
        var sample = RequireSample();
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var result = new WindowsSignatureVerifier(NullAppLog.Instance).Verify(sample, "johannes schindelin");

        Assert.True(result.IsValid, result.Error);
        Assert.Equal("Johannes Schindelin", result.Signer);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Signed_installer_is_valid_when_no_signer_is_expected()
    {
        var sample = RequireSample();
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.True(new WindowsSignatureVerifier(NullAppLog.Instance).Verify(sample, null).IsValid);
    }

    [Fact]
    public void Wrong_expected_signer_is_invalid()
    {
        var sample = RequireSample();
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var result = new WindowsSignatureVerifier(NullAppLog.Instance).Verify(sample, "NVIDIA Corporation");

        Assert.False(result.IsValid);
        Assert.Equal("Johannes Schindelin", result.Signer);
        Assert.Contains("NVIDIA Corporation", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Tampered_copy_is_invalid()
    {
        var sample = RequireSample();
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var copy = Path.Combine(_dir, "tampered.exe");
        File.Copy(sample, copy);
        using (var stream = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.Position = stream.Length / 2;
            var b = stream.ReadByte();
            stream.Position = stream.Length / 2;
            stream.WriteByte((byte)(b ^ 0xFF));
        }

        var result = new WindowsSignatureVerifier(NullAppLog.Instance).Verify(copy, "Johannes Schindelin");

        Assert.False(result.IsValid);
        Assert.Contains("changed after it was signed", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Unsigned_file_is_invalid()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Authenticode checks run on Windows only.");
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var unsigned = Path.Combine(_dir, "unsigned.exe");
        File.WriteAllBytes(unsigned, [0x4D, 0x5A, .. new byte[4096]]);

        var result = new WindowsSignatureVerifier(NullAppLog.Instance).Verify(unsigned, null);

        Assert.False(result.IsValid);
        Assert.Null(result.Signer);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Fact]
    public void Missing_file_is_invalid()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Authenticode checks run on Windows only.");
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.False(new WindowsSignatureVerifier(NullAppLog.Instance).Verify(Path.Combine(_dir, "nope.exe"), null).IsValid);
    }

    [Theory]
    [InlineData("CN=Johannes Schindelin, O=Johannes Schindelin, S=Nordrhein-Westfalen, C=DE", "johannes schindelin", true)]
    [InlineData("CN=NVIDIA Corporation, O=NVIDIA Corporation, L=Santa Clara, S=California, C=US", "NVIDIA", true)]
    [InlineData("CN=HP Inc., O=HP Inc., L=Palo Alto, S=California, C=US", "HP Inc.", true)]
    [InlineData("CN=HP Inc., O=HP Inc., L=Palo Alto, S=California, C=US", "Dell", false)]
    [InlineData("CN=Anything", null, true)]
    [InlineData("CN=Anything", "  ", true)]
    public void Signer_matching_is_a_case_insensitive_contains(string subject, string? expected, bool matches) =>
        Assert.Equal(matches, SignatureErrors.SignerMatches(subject, expected));

    [Fact]
    public void Common_name_is_extracted_from_the_subject()
    {
        Assert.Equal("NVIDIA Corporation", SignatureErrors.CommonName("CN=NVIDIA Corporation, O=NVIDIA Corporation, C=US"));
        Assert.Equal("O=No CN Here, C=US", SignatureErrors.CommonName("O=No CN Here, C=US"));
    }

    [Theory]
    [InlineData(SignatureErrors.CryptERevocationOffline, true)]
    [InlineData(SignatureErrors.CertERevocationFailure, true)]
    [InlineData(SignatureErrors.CryptENoRevocationCheck, true)]
    [InlineData(SignatureErrors.CertERevoked, false)]
    [InlineData(SignatureErrors.TrustEBadDigest, false)]
    public void Only_unreachable_revocation_triggers_the_offline_retry(int hresult, bool expected) =>
        Assert.Equal(expected, SignatureErrors.IsRevocationUnavailable(hresult));

    [Fact]
    public void Error_messages_are_plain_english()
    {
        Assert.Contains("not digitally signed", SignatureErrors.Describe(SignatureErrors.TrustENoSignature), StringComparison.Ordinal);
        Assert.Contains("revoked", SignatureErrors.Describe(SignatureErrors.CertERevoked), StringComparison.Ordinal);
        Assert.Contains("0x80070005", SignatureErrors.Describe(unchecked((int)0x80070005)), StringComparison.Ordinal);
    }
}
