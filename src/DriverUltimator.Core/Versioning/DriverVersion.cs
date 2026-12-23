using System.Globalization;
using System.Text.RegularExpressions;

namespace DriverUltimator.Core.Versioning;

/// <summary>
/// A dotted numeric driver version such as "31.0.101.2130", "621.47" or "10.1.2875.0^".
/// Missing parts count as zero, so "1.2" equals "1.2.0.0", and leading zeros are ignored, so
/// "09.21.00.4561" equals "9.21.0.4561". Anything after the first non-numeric character in a part
/// is ignored ("2a" reads as 2, "1.2.3 Rev.A" as 1.2.3). A version written as a date alone
/// ("2024-08-13" or "08/13/2024") reads as year, month, day. Dell's letter revisions ("A12") are
/// not versions.
/// </summary>
public sealed partial class DriverVersion : IComparable<DriverVersion>, IEquatable<DriverVersion>
{
    private readonly long[] _parts;

    private DriverVersion(long[] parts, string original, bool isDate = false)
    {
        _parts = parts;
        Original = original;
        IsDate = isDate;
    }

    public string Original { get; }

    /// <summary>
    /// True when the version was written as a date alone ("2024-08-13"). Its parts are year, month and day,
    /// which say nothing when compared with a dotted version such as 31.0.101.2130.
    /// </summary>
    public bool IsDate { get; }

    public IReadOnlyList<long> Parts => _parts;

    public static bool TryParse(string? text, out DriverVersion version)
    {
        version = null!;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim().TrimStart('v', 'V').TrimEnd('^');
        if (DateParts(trimmed) is { } date)
        {
            version = new DriverVersion(date, text.Trim(), isDate: true);
            return true;
        }

        var pieces = trimmed.Split('.', StringSplitOptions.TrimEntries);
        var parts = new List<long>(pieces.Length);
        foreach (var piece in pieces)
        {
            var digits = 0;
            while (digits < piece.Length && char.IsAsciiDigit(piece[digits]))
            {
                digits++;
            }

            if (digits == 0)
            {
                break;
            }

            if (!long.TryParse(piece.AsSpan(0, digits), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                return false;
            }

            parts.Add(value);
            if (digits < piece.Length)
            {
                break;
            }
        }

        if (parts.Count == 0)
        {
            return false;
        }

        version = new DriverVersion([.. parts], text.Trim());
        return true;
    }

    public static DriverVersion? ParseOrNull(string? text) => TryParse(text, out var v) ? v : null;

    /// <summary>
    /// Year, month and day of a version written only as a date. Read part by part, "2024-08-13" would
    /// stop at the first dash and equal every other date in 2024, and "08/13/2024" would read as 8.
    /// </summary>
    private static long[]? DateParts(string text)
    {
        var iso = IsoDateRegex().Match(text);
        var us = iso.Success ? iso : UsDateRegex().Match(text);
        if (!us.Success)
        {
            return null;
        }

        var year = int.Parse(us.Groups["y"].Value, CultureInfo.InvariantCulture);
        var month = int.Parse(us.Groups["m"].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(us.Groups["d"].Value, CultureInfo.InvariantCulture);
        return month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? [year, month, day]
            : null;
    }

    [GeneratedRegex(@"^(?<y>(?:19|20)\d{2})-(?<m>\d{1,2})-(?<d>\d{1,2})$")]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"^(?<m>\d{1,2})/(?<d>\d{1,2})/(?<y>(?:19|20)\d{2})$")]
    private static partial Regex UsDateRegex();

    /// <summary>
    /// Compares two version strings. Unparseable versions sort below parseable ones.
    /// Returns &gt; 0 when <paramref name="a"/> is newer.
    /// </summary>
    public static int Compare(string? a, string? b)
    {
        var va = ParseOrNull(a);
        var vb = ParseOrNull(b);
        return (va, vb) switch
        {
            (null, null) => 0,
            (null, _) => -1,
            (_, null) => 1,
            _ => va.CompareTo(vb),
        };
    }

    public int CompareTo(DriverVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var length = Math.Max(_parts.Length, other._parts.Length);
        for (var i = 0; i < length; i++)
        {
            var x = i < _parts.Length ? _parts[i] : 0;
            var y = i < other._parts.Length ? other._parts[i] : 0;
            if (x != y)
            {
                return x.CompareTo(y);
            }
        }

        return 0;
    }

    public bool Equals(DriverVersion? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is DriverVersion v && Equals(v);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        var end = _parts.Length;
        while (end > 0 && _parts[end - 1] == 0)
        {
            end--;
        }

        for (var i = 0; i < end; i++)
        {
            hash.Add(_parts[i]);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => Original;

    public static bool operator >(DriverVersion a, DriverVersion b) => a.CompareTo(b) > 0;

    public static bool operator <(DriverVersion a, DriverVersion b) => a.CompareTo(b) < 0;

    public static bool operator >=(DriverVersion a, DriverVersion b) => a.CompareTo(b) >= 0;

    public static bool operator <=(DriverVersion a, DriverVersion b) => a.CompareTo(b) <= 0;

    public static bool operator ==(DriverVersion? a, DriverVersion? b) => a is null ? b is null : a.Equals(b);

    public static bool operator !=(DriverVersion? a, DriverVersion? b) => !(a == b);
}
