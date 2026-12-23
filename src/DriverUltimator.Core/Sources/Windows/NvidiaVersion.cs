namespace DriverUltimator.Core.Sources.Windows;

/// <summary>Converts between the Windows driver version of an NVIDIA driver and NVIDIA's public version.</summary>
public static class NvidiaVersion
{
    /// <summary>
    /// Windows shows NVIDIA drivers as e.g. 32.0.15.6147; NVIDIA calls the same driver 561.47.
    /// Join the digits of part 3 with part 4 padded to four digits ("15" + "6147"), keep the last five
    /// digits ("56147") and put a dot after the third ("561.47"). Returns null for anything else.
    /// </summary>
    public static string? FromWindowsVersion(string? windowsVersion)
    {
        if (string.IsNullOrWhiteSpace(windowsVersion))
        {
            return null;
        }

        var parts = windowsVersion.Trim().Split('.');
        if (parts.Length != 4 || parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit)) || parts[3].Length > 4)
        {
            return null;
        }

        var digits = parts[2] + parts[3].PadLeft(4, '0');
        if (digits.Length < 5)
        {
            return null;
        }

        var last5 = digits[^5..];
        return $"{last5[..3]}.{last5[3..]}";
    }
}
