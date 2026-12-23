using System.Text;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Search;

/// <summary>Small decisions the search screen makes, kept here so they can be tested.</summary>
public static class FinderHelpers
{
    private const int MaxFolderNameLength = 60;

    /// <summary>
    /// Names Windows keeps for devices. A folder named one of them, even with an extension or trailing
    /// spaces ("NUL.txt", "con .txt"), opens the device instead, so nothing lands in a folder.
    /// </summary>
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    /// <summary>Placeholders firmware puts where a product or SKU should be; they find nothing.</summary>
    private static readonly HashSet<string> PlaceholderKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Unknown", "Default", "Undefined", "Empty", "SKU", "NA",
    };

    /// <summary>
    /// A folder name made from a model name or search text. Characters Windows doesn't allow in a
    /// name (a hardware ID's backslashes, for one) become spaces, runs of space fold, invisible
    /// characters go, a device name such as "NUL" gets " drivers" added, trailing dots and spaces go,
    /// and the result is at most 60 characters. Falls back to "Drivers".
    /// </summary>
    public static string FolderNameFor(string? text)
    {
        var sb = new StringBuilder(text?.Length ?? 0);
        foreach (var ch in text ?? string.Empty)
        {
            if (char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format)
            {
                continue;
            }

            sb.Append(char.IsControl(ch) || char.IsWhiteSpace(ch) || "<>:\"/\\|?*".Contains(ch, StringComparison.Ordinal) ? ' ' : ch);
        }

        var name = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');

        // Windows reads only what comes before the first dot, less trailing spaces, as the device name.
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        var stemLength = dot >= 0 ? dot : name.Length;
        var stem = name[..stemLength].TrimEnd(' ');
        if (ReservedNames.Contains(stem))
        {
            name = stem + " drivers" + name[stemLength..];
        }

        if (name.Length > MaxFolderNameLength)
        {
            var cut = char.IsHighSurrogate(name[MaxFolderNameLength - 1]) ? MaxFolderNameLength - 1 : MaxFolderNameLength;
            name = name[..cut];
        }

        name = name.TrimEnd('.', ' ');
        return name.Length == 0 ? "Drivers" : name;
    }

    /// <summary>
    /// What to search for to find this PC in its maker's catalog: the key the catalog lists it under
    /// (HP baseboard ID, Dell system SKU, Lenovo machine type), or else its model name. Null when the
    /// PC doesn't say what it is.
    /// </summary>
    public static string? ThisPcQuery(SystemInfo system)
    {
        ArgumentNullException.ThrowIfNull(system);
        string? key = CatalogIdFor(system) switch
        {
            "hp" => system.BaseboardProduct,
            "dell" => system.SystemSku,
            "lenovo" => system.LenovoMachineType,
            _ => null,
        };

        if (key?.Trim() is { Length: >= DriverFinder.MinQueryLength } trimmed && IsRealKey(trimmed))
        {
            return trimmed;
        }

        var model = DriverFinder.Normalize(system.Model);
        return model.Length >= DriverFinder.MinQueryLength ? model : null;
    }

    /// <summary>The <see cref="IModelCatalog.Id"/> of this PC's maker ("hp", "dell" or "lenovo"), or null for other makers.</summary>
    public static string? CatalogIdFor(SystemInfo system)
    {
        ArgumentNullException.ThrowIfNull(system);
        var maker = system.Manufacturer ?? string.Empty;
        return maker.Contains("HP", StringComparison.OrdinalIgnoreCase) || maker.Contains("Hewlett", StringComparison.OrdinalIgnoreCase) ? "hp"
            : maker.Contains("Dell", StringComparison.OrdinalIgnoreCase) ? "dell"
            : maker.Contains("Lenovo", StringComparison.OrdinalIgnoreCase) ? "lenovo"
            : null;
    }

    /// <summary>Catalog keys are short runs of letters and digits; firmware placeholders are not.</summary>
    private static bool IsRealKey(string key) =>
        key.All(char.IsAsciiLetterOrDigit) && key.Any(c => c != '0') && !PlaceholderKeys.Contains(key);

    /// <summary>
    /// True when a found model is the catalog's entry for this PC: its key, its name or one of its
    /// aliases is what <see cref="ThisPcQuery"/> searched for (case and punctuation aside). Prefer the
    /// overload that takes the PC's <see cref="SystemInfo"/>: makers' keys look alike.
    /// </summary>
    public static bool IsThisPc(ModelMatch model, string? thisPcQuery) => IsThisPc(model, thisPcQuery, null);

    /// <summary>
    /// As <see cref="IsThisPc(ModelMatch, string?)"/>, but a key or alias only counts in this PC's own
    /// maker's catalog: an HP baseboard ID and a Dell SKU are both four hex digits, so a Dell PC's
    /// "0A20" must not pick an HP model listed under the same letters. A matching name counts anywhere.
    /// </summary>
    public static bool IsThisPc(ModelMatch model, string? thisPcQuery, SystemInfo? system)
    {
        ArgumentNullException.ThrowIfNull(model);
        var wanted = thisPcQuery is null ? string.Empty : SearchText.Compact(thisPcQuery);
        if (wanted.Length == 0)
        {
            return false;
        }

        if (SearchText.Compact(model.Name) == wanted)
        {
            return true;
        }

        var keyCounts = system is null
            || string.Equals(CatalogIdFor(system), model.CatalogId, StringComparison.OrdinalIgnoreCase);
        return keyCounts
            && (SearchText.Compact(model.Key) == wanted || model.Aliases.Any(a => SearchText.Compact(a) == wanted));
    }

    /// <summary>
    /// The Windows version to show first. For this PC, the catalog for its own Windows: same Windows
    /// 10 or 11, newest build not past its own, else the oldest above it. Otherwise the newest.
    /// </summary>
    public static CatalogOs? PickOs(IReadOnlyList<CatalogOs> options, int? windowsBuild)
    {
        if (options.Count == 0)
        {
            return null;
        }

        if (windowsBuild is not { } build || build <= 0)
        {
            return options[0];
        }

        var isWindows11 = build >= 22000;
        var sameFamily = options.Where(o => o.IsWindows11 == isWindows11).ToList();
        if (sameFamily.Count == 0)
        {
            return options[0];
        }

        return sameFamily.Where(o => o.Build != 0 && o.Build <= build).MaxBy(o => o.Build)
            ?? sameFamily.Where(o => o.Build > build).MinBy(o => o.Build)
            ?? sameFamily[0];
    }
}
