using DriverUltimator.Core.Versioning;

namespace DriverUltimator.Tests.Engine;

public class DriverVersionTests
{
    [Theory]
    [InlineData("31.0.101.2145", "31.0.101.2130", 1)]
    [InlineData("31.0.101.2130", "31.0.101.2145", -1)]
    [InlineData("1.2", "1.2.0.0", 0)]
    [InlineData("10.1.2875.0^", "10.1.2875.0", 0)]
    [InlineData("v2.10", "2.9", 1)]
    [InlineData("621.47", "561.09", 1)]
    [InlineData("23.110.0.5", "20.70.16.4", 1)]
    [InlineData("9.0.232.40", "9.0.234.10", -1)]
    public void Compare_orders_numerically(string a, string b, int expectedSign)
    {
        Assert.Equal(expectedSign, Math.Sign(DriverVersion.Compare(a, b)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    public void Unparseable_versions_sort_below_real_ones(string? junk)
    {
        Assert.True(DriverVersion.Compare("1.0", junk) > 0);
        Assert.False(DriverVersion.TryParse(junk, out _));
    }

    [Fact]
    public void Non_numeric_suffix_is_ignored()
    {
        Assert.True(DriverVersion.TryParse("2.1.17-beta", out var v));
        Assert.Equal([2L, 1L, 17L], v.Parts);
    }

    [Theory]
    // HP's catalog writes the Intel SST driver as 09.21.00.4561; Windows reports 9.21.0.4561.
    [InlineData("09.21.00.4561", "9.21.0.4561", 0)]
    [InlineData("1.2.3", "1.2.3.0", 0)]
    [InlineData("1.2.3", "1.2.3.1", -1)]
    [InlineData("1.2.4", "1.2.3.9", 1)]
    // HP BIOS SoftPaqs: "01.31.00 Rev.A" is the same firmware as 1.31.0.0; a re-release (Rev.B) is not newer.
    [InlineData("01.31.00 Rev.A", "1.31.0.0", 0)]
    [InlineData("1.2.3 Rev.B", "1.2.3 Rev.A", 0)]
    [InlineData("1.2.4 Rev.A", "1.2.3", 1)]
    public void Edge_case_versions_compare_as_expected(string a, string b, int expectedSign)
    {
        Assert.Equal(expectedSign, Math.Sign(DriverVersion.Compare(a, b)));
    }

    [Theory]
    [InlineData("2024-08-13", "2024-01-05", 1)]
    [InlineData("2024-01-05", "2024-08-13", -1)]
    [InlineData("2023-12-31", "2024-01-01", -1)]
    [InlineData("08/13/2024", "01/05/2024", 1)]
    [InlineData("12/31/2023", "1/1/2024", -1)]
    [InlineData("2024-8-13", "2024-08-13", 0)]
    public void Date_only_versions_compare_by_the_whole_date(string a, string b, int expectedSign)
    {
        Assert.Equal(expectedSign, Math.Sign(DriverVersion.Compare(a, b)));
    }

    [Fact]
    public void Date_only_versions_read_as_year_month_day()
    {
        Assert.Equal([2024L, 8L, 13L], DriverVersion.ParseOrNull("08/13/2024")!.Parts);
        Assert.Equal([2024L, 8L, 13L], DriverVersion.ParseOrNull("2024-08-13")!.Parts);
    }

    [Fact]
    public void Dell_letter_revisions_are_not_versions()
    {
        // Dell's "A12" is a package revision, not a driver version: it must never decide an update.
        Assert.False(DriverVersion.TryParse("A12", out _));
        Assert.Equal(0, DriverVersion.Compare("A12", "A11"));
        Assert.True(DriverVersion.Compare("31.0.101.2130", "A12") > 0);
    }

    [Fact]
    public void Equal_versions_with_trailing_zeros_share_a_hash()
    {
        Assert.Equal(DriverVersion.ParseOrNull("1.2")!.GetHashCode(), DriverVersion.ParseOrNull("1.2.0")!.GetHashCode());
    }
}
