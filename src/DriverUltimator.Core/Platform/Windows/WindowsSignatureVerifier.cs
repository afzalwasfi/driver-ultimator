using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DriverUltimator.Core.Abstractions;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Platform.Windows;

/// <summary>
/// Checks a file's embedded Authenticode signature with WinVerifyTrust and, when asked, that the signer's
/// certificate subject contains the expected vendor name.
/// </summary>
/// <remarks>
/// Revocation: the first check asks Windows to verify revocation for the whole chain except the root.
/// If that check only fails because revocation information cannot be fetched (offline, captive portal,
/// CRL server down), it is repeated without revocation checking and a warning is logged, so installs work
/// offline. A certificate that Windows positively knows is revoked still fails.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class WindowsSignatureVerifier(IAppLog log) : ISignatureVerifier
{
    public bool IsSupported => true;

    public SignatureResult Verify(string filePath, string? expectedSigner)
    {
        if (!File.Exists(filePath))
        {
            return new SignatureResult(false, null, $"The file {filePath} does not exist, so its signature could not be checked.");
        }

        var result = WinTrust.Verify(filePath, checkRevocation: true);
        if (SignatureErrors.IsRevocationUnavailable(result))
        {
            log.Warn($"Could not reach the certificate revocation servers for {Path.GetFileName(filePath)} (0x{result:X8}); checking the signature without revocation.");
            result = WinTrust.Verify(filePath, checkRevocation: false);
        }

        if (result != 0)
        {
            return new SignatureResult(false, null, SignatureErrors.Describe(result));
        }

        var subject = SignerSubject(filePath);
        if (subject is null)
        {
            return new SignatureResult(false, null, "Windows accepted the signature but the signing certificate could not be read. The file was not trusted.");
        }

        var signer = SignatureErrors.CommonName(subject);
        if (!SignatureErrors.SignerMatches(subject, expectedSigner))
        {
            return new SignatureResult(false, signer, $"The file is signed by \"{signer}\", not by \"{expectedSigner}\" as expected. It was not installed.");
        }

        return new SignatureResult(true, signer, null);
    }

    private X500DistinguishedName? SignerSubject(string filePath)
    {
        try
        {
            // Reads the signer certificate of the embedded signature. The API is obsolete only because it can
            // load certificates without validating them; here WinVerifyTrust has already validated this file.
#pragma warning disable SYSLIB0057
            using var certificate = X509Certificate.CreateFromSignedFile(filePath);
#pragma warning restore SYSLIB0057

            // The parsed name, not the display string: a value containing ", O=..." cannot pose as another field.
            using var parsed = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            return parsed.SubjectName;
        }
        catch (CryptographicException ex)
        {
            log.Warn($"Could not read the signer of {Path.GetFileName(filePath)}: {ex.Message}");
            return null;
        }
    }
}

/// <summary>Turns WinVerifyTrust results into plain-English messages and matches signer names. Pure.</summary>
internal static class SignatureErrors
{
    public const int TrustENoSignature = unchecked((int)0x800B0100);
    public const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);
    public const int TrustEProviderUnknown = unchecked((int)0x800B0001);
    public const int TrustESubjectNotTrusted = unchecked((int)0x800B0004);
    public const int TrustEBadDigest = unchecked((int)0x80096010);
    public const int TrustEExplicitDistrust = unchecked((int)0x800B0111);
    public const int CertEExpired = unchecked((int)0x800B0101);
    public const int CertERevoked = unchecked((int)0x800B010C);
    public const int CertEUntrustedRoot = unchecked((int)0x800B0109);
    public const int CertEChaining = unchecked((int)0x800B010A);
    public const int CertERevocationFailure = unchecked((int)0x800B010E);
    public const int CryptERevocationOffline = unchecked((int)0x80092013);
    public const int CryptENoRevocationCheck = unchecked((int)0x80092012);
    public const int CryptEFileError = unchecked((int)0x80092003);

    /// <summary>True when the only problem is that revocation status could not be fetched.</summary>
    public static bool IsRevocationUnavailable(int hresult) =>
        hresult is CryptERevocationOffline or CryptENoRevocationCheck or CertERevocationFailure;

    public static string Describe(int hresult) => hresult switch
    {
        TrustENoSignature or TrustESubjectFormUnknown or TrustEProviderUnknown =>
            "The file is not digitally signed, so there is no proof it comes from the vendor. It was not installed.",
        TrustEBadDigest =>
            "The file was changed after it was signed (its contents do not match the signature). It may be damaged or tampered with. Delete it and download it again.",
        CertERevoked =>
            "The certificate used to sign the file has been revoked by its issuer. Do not install this file.",
        TrustEExplicitDistrust =>
            "The file is signed with a certificate that Windows has been told not to trust. Do not install this file.",
        CertEExpired =>
            "The file's signing certificate has expired and the signature has no valid timestamp. Get a newer version from the vendor.",
        CertEUntrustedRoot or CertEChaining =>
            "The file's signature does not chain to a certificate authority Windows trusts. Check that Windows root certificates are up to date, then try again.",
        TrustESubjectNotTrusted =>
            "Windows does not trust this file's signature. It was not installed.",
        CryptEFileError =>
            "The file could not be read to check its signature. Make sure no other program is using it and try again.",
        _ => $"Windows could not verify the file's digital signature (error 0x{hresult:X8}). It was not installed.",
    };

    private const string CommonNameOid = "2.5.4.3";
    private const string OrganizationOid = "2.5.4.10";

    /// <summary>
    /// True when no signer is expected, or the certificate's common name or organization contains the expected
    /// name as whole words, ignoring case. Other fields (locality, state, OU) never count, and neither does the
    /// name inside a longer word: "Dell" matches "Dell Inc" but not "Cordell Software" or "L=Dell Rapids".
    /// </summary>
    public static bool SignerMatches(X500DistinguishedName subject, string? expectedSigner)
    {
        if (string.IsNullOrWhiteSpace(expectedSigner))
        {
            return true;
        }

        var expected = expectedSigner.Trim();
        foreach (var part in subject.EnumerateRelativeDistinguishedNames())
        {
            if (!part.HasMultipleElements
                && part.GetSingleElementType().Value is CommonNameOid or OrganizationOid
                && part.GetSingleElementValue() is { } value
                && ContainsWholeWords(value, expected))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The CN of a distinguished name, or the whole name when it has none.</summary>
    public static string CommonName(X500DistinguishedName subject)
    {
        foreach (var part in subject.EnumerateRelativeDistinguishedNames())
        {
            if (!part.HasMultipleElements && part.GetSingleElementType().Value == CommonNameOid && part.GetSingleElementValue() is { Length: > 0 } cn)
            {
                return cn;
            }
        }

        return subject.Name;
    }

    private static bool ContainsWholeWords(string value, string expected)
    {
        for (var start = value.IndexOf(expected, StringComparison.OrdinalIgnoreCase);
             start >= 0;
             start = value.IndexOf(expected, start + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = start + expected.Length;
            if ((start == 0 || !char.IsLetterOrDigit(value[start - 1])) && (end == value.Length || !char.IsLetterOrDigit(value[end])))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>P/Invoke for WinVerifyTrust with WINTRUST_ACTION_GENERIC_VERIFY_V2.</summary>
[SupportedOSPlatform("windows")]
internal static class WinTrust
{
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdRevokeWholeChain = 1;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdRevocationCheckChainExcludeRoot = 0x80;

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>Returns 0 when the embedded signature is valid and trusted, otherwise the HRESULT.</summary>
    public static int Verify(string filePath, bool checkRevocation)
    {
        var path = Marshal.StringToHGlobalUni(filePath);
        var fileInfo = new WinTrustFileInfo
        {
            CbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            FilePath = path,
        };
        var fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        var data = new WinTrustData
        {
            CbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
            UiChoice = WtdUiNone,
            RevocationChecks = checkRevocation ? WtdRevokeWholeChain : WtdRevokeNone,
            UnionChoice = WtdChoiceFile,
            File = fileInfoPtr,
            StateAction = WtdStateActionVerify,
            ProvFlags = checkRevocation ? WtdRevocationCheckChainExcludeRoot : 0,
        };
        var dataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);
            Marshal.StructureToPtr(data, dataPtr, fDeleteOld: false);
            var action = GenericVerifyV2;
            var result = WinVerifyTrust(IntPtr.Zero, ref action, dataPtr);

            // Release the state WinVerifyTrust allocated.
            data = Marshal.PtrToStructure<WinTrustData>(dataPtr);
            data.StateAction = WtdStateActionClose;
            Marshal.StructureToPtr(data, dataPtr, fDeleteOld: false);
            _ = WinVerifyTrust(IntPtr.Zero, ref action, dataPtr);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(dataPtr);
            Marshal.FreeHGlobal(fileInfoPtr);
            Marshal.FreeHGlobal(path);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid actionId, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint CbStruct;
        public IntPtr FilePath;
        public IntPtr File;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint CbStruct;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }
}
