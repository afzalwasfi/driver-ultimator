using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Search;

/// <summary>A PC model a vendor catalog knows, found by name or by its catalog key.</summary>
/// <param name="CatalogId">The <see cref="IModelCatalog.Id"/> that found it, e.g. "hp".</param>
/// <param name="Vendor">Shown to the user, e.g. "HP".</param>
/// <param name="Name">The vendor's model name, e.g. "HP EliteBook 840 G5 Notebook PC".</param>
/// <param name="Key">
/// What the catalog needs to list the model's drivers: the HP baseboard SystemID ("83B2"), the Dell
/// systemID ("0A20") or the Lenovo machine type ("20L5"). Also matched by the search.
/// </param>
public sealed record ModelMatch(string CatalogId, string Vendor, string Name, string Key)
{
    /// <summary>Other names and keys the vendor lists for the same model (shown as "also sold as").</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];
}

/// <summary>A Windows version a model has a driver catalog for.</summary>
/// <param name="Id">Catalog-specific value passed back to <see cref="IModelCatalog.GetDriversAsync"/>.</param>
/// <param name="Display">Shown to the user, e.g. "Windows 11, version 24H2".</param>
/// <param name="IsWindows11">True for Windows 11 catalogs.</param>
/// <param name="Build">Windows build the catalog targets, used to order and to preselect; 0 when unknown.</param>
public sealed record CatalogOs(string Id, string Display, bool IsWindows11, int Build);

/// <summary>
/// One vendor's model catalog (HP, Dell, Lenovo): find models by name or key, then list every driver
/// the vendor publishes for one of them. Results are <see cref="DriverOffer"/>s with
/// <see cref="DriverOffer.DeviceInstanceId"/> null, a <see cref="DriverOffer.Download"/> carrying the
/// vendor checksum and expected signer, and the vendor's <see cref="InstallSpec"/>.
/// </summary>
public interface IModelCatalog
{
    /// <summary>Stable lower-case ID, e.g. "hp".</summary>
    string Id { get; }

    /// <summary>e.g. "HP official catalog".</summary>
    string DisplayName { get; }

    /// <summary>
    /// Models whose name or key matches every word of <paramref name="query"/> (case-insensitive,
    /// punctuation ignored), best matches first, at most <paramref name="limit"/>. Empty when none match.
    /// Network or parse failures may throw; the finder records them and carries on.
    /// </summary>
    Task<IReadOnlyList<ModelMatch>> FindModelsAsync(string query, int limit, CancellationToken ct);

    /// <summary>The Windows versions the vendor has a catalog for, newest first. Empty when none.</summary>
    Task<IReadOnlyList<CatalogOs>> GetOsOptionsAsync(ModelMatch model, CancellationToken ct);

    /// <summary>
    /// Every driver, firmware and BIOS package the vendor lists for <paramref name="model"/> on
    /// <paramref name="os"/>, one offer per package (no duplicates), newest version of each package only.
    /// </summary>
    Task<IReadOnlyList<DriverOffer>> GetDriversAsync(ModelMatch model, CatalogOs os, IProgress<string>? status, CancellationToken ct);
}

/// <summary>
/// Free-text driver search across devices from any maker, for example "Intel AX201", "Realtek audio",
/// "RTX 3060" or a hardware ID like "PCI\VEN_8086&amp;DEV_9D71". Backed by the Microsoft Update Catalog.
/// </summary>
public interface IDriverSearch
{
    string Id { get; }

    string DisplayName { get; }

    /// <summary>
    /// Matching driver packages, newest first, at most <paramref name="limit"/>, each with a resolved
    /// <see cref="DriverOffer.Download"/>. Empty when nothing matches. Network failures may throw.
    /// </summary>
    Task<IReadOnlyList<DriverOffer>> SearchAsync(string query, int limit, IProgress<string>? status, CancellationToken ct);
}

/// <summary>What one search across every catalog found.</summary>
public sealed record FinderResult(
    string Query,
    IReadOnlyList<ModelMatch> Models,
    IReadOnlyList<DriverOffer> Drivers,
    IReadOnlyList<SourceReport> Sources);

/// <summary>The outcome of saving one package to a folder.</summary>
/// <param name="Offer">The package.</param>
/// <param name="FilePath">Where it was saved, or null when it failed.</param>
/// <param name="Signer">The verified Authenticode signer, when the file is signed and checked.</param>
/// <param name="Error">Why it failed, in words for the user, or null on success.</param>
public sealed record SavedDriver(DriverOffer Offer, string? FilePath, string? Signer, string? Error)
{
    public bool Succeeded => FilePath is not null && Error is null;
}
