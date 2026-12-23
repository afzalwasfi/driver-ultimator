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

    [Fact]
    public void Equal_versions_with_trailing_zeros_share_a_hash()
    {
        Assert.Equal(DriverVersion.ParseOrNull("1.2")!.GetHashCode(), DriverVersion.ParseOrNull("1.2.0")!.GetHashCode());
    }
}
