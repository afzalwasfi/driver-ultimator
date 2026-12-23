namespace DriverUltimator.Core.Models;

public enum InstallStage
{
    Queued,
    Downloading,
    Verifying,
    Installing,
    Succeeded,
    SucceededRebootRequired,
    Failed,
    Skipped,
    OpenedInBrowser,
}

public sealed record DownloadProgress(long BytesReceived, long? TotalBytes)
{
    public double? Fraction => TotalBytes is > 0 ? (double)BytesReceived / TotalBytes.Value : null;
}

public sealed record InstallProgress(DriverOffer Offer, InstallStage Stage, double? Fraction = null, string? Message = null);

public sealed record InstallResult(DriverOffer Offer, InstallStage Stage, int? ExitCode, string? Message)
{
    public bool Succeeded => Stage is InstallStage.Succeeded or InstallStage.SucceededRebootRequired or InstallStage.OpenedInBrowser;

    public bool RebootRequired => Stage == InstallStage.SucceededRebootRequired;
}

public sealed record SignatureResult(bool IsValid, string? Signer, string? Error);

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
