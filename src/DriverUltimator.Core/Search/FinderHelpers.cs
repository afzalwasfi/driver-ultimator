using System.Text;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Core.Search;

/// <summary>Small decisions the search screen makes, kept here so they can be tested.</summary>
public static class FinderHelpers
{
    private const int MaxFolderNameLength = 60;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// A folder name made from a model name or search text. Characters Windows doesn't allow in a
    /// name (a hardware ID's backslashes, for one) become spaces, runs of space fold, trailing dots
    /// and spaces go, and the result is at most 60 characters. Falls back to "Drivers".
    /// </summary>
    public static string FolderNameFor(string? text)
    {
        var sb = new StringBuilder(text?.Length ?? 0);
        foreach (var ch in text ?? string.Empty)
        {
            sb.Append(ch < 32 || "<>:\"/\\|?*".Contains(ch, StringComparison.Ordinal) ? ' ' : ch);
        }

        var name = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > MaxFolderNameLength)
        {
            name = name[..MaxFolderNameLength];
        }

        name = name.TrimEnd('.', ' ');
        if (name.Length == 0)
        {
            return "Drivers";
        }

        var stem = name.Split('.')[0];
        return ReservedNames.Contains(stem) ? name + " drivers" : name;
    }

    /// <summary>
    /// What to search for to find this PC in its maker's catalog: the key the catalog lists it under
    /// (HP baseboard ID, Dell system SKU, Lenovo machine type), or else its model name. Null when the
    /// PC doesn't say what it is.
    /// </summary>
    public static string? ThisPcQuery(SystemInfo system)
    {
        var maker = system.Manufacturer ?? string.Empty;
        string? key =
            maker.Contains("HP", StringComparison.OrdinalIgnoreCase) || maker.Contains("Hewlett", StringComparison.OrdinalIgnoreCase)
                ? system.BaseboardProduct
            : maker.Contains("Dell", StringComparison.OrdinalIgnoreCase) ? system.SystemSku
            : maker.Contains("Lenovo", StringComparison.OrdinalIgnoreCase) ? system.LenovoMachineType
            : null;

        if (!string.IsNullOrWhiteSpace(key) && key.Trim().Length >= DriverFinder.MinQueryLength)
        {
            return key.Trim();
        }

        return string.IsNullOrWhiteSpace(system.Model) ? null : DriverFinder.Normalize(system.Model);
    }

    /// <summary>True when a found model is the catalog's entry for this PC.</summary>
    public static bool IsThisPc(ModelMatch model, string? thisPcQuery) =>
        thisPcQuery is not null
        && (string.Equals(model.Key, thisPcQuery, StringComparison.OrdinalIgnoreCase)
            || model.Aliases.Any(a => string.Equals(a, thisPcQuery, StringComparison.OrdinalIgnoreCase)));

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

        if (windowsBuild is not { } build)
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
