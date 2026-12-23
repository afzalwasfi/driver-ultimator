using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;

namespace DriverUltimator.Tests.Search;

public class FinderHelpersTests
{
    [Theory]
    [InlineData("HP EliteBook 840 G5 Notebook PC", "HP EliteBook 840 G5 Notebook PC")]
    [InlineData(@"PCI\VEN_8086&DEV_9D71", "PCI VEN_8086&DEV_9D71")]
    [InlineData("Model: \"X1\" <2020> | rev?*", "Model X1 2020 rev")]
    [InlineData("ThinkPad T480 ...", "ThinkPad T480")]
    [InlineData("  ", "Drivers")]
    [InlineData(null, "Drivers")]
    [InlineData("con", "con drivers")]
    [InlineData("NUL.txt", "NUL.txt drivers")]
    public void Folder_names_are_safe_on_Windows(string? text, string expected) =>
        Assert.Equal(expected, FinderHelpers.FolderNameFor(text));

    [Fact]
    public void Long_folder_names_are_cut_without_a_trailing_space()
    {
        var name = FinderHelpers.FolderNameFor(new string('a', 59) + " bcd");

        Assert.Equal(new string('a', 59), name);
    }

    private static SystemInfo Pc(string maker, string? model = null, string? board = null, string? sku = null, string? machineType = null) => new()
    {
        Os = OsFamily.Windows,
        OsName = "Windows 10 Pro",
        OsVersion = "10.0.19045",
        Architecture = "x64",
        Manufacturer = maker,
        Model = model,
        BaseboardProduct = board,
        SystemSku = sku,
        LenovoMachineType = machineType,
    };

    [Fact]
    public void This_PC_is_searched_by_the_key_its_maker_uses()
    {
        Assert.Equal("83B2", FinderHelpers.ThisPcQuery(Pc("HP", "HP EliteBook 840 G5", board: "83B2")));
        Assert.Equal("0A20", FinderHelpers.ThisPcQuery(Pc("Dell Inc.", "Latitude 7420", sku: "0A20")));
        Assert.Equal("20L5", FinderHelpers.ThisPcQuery(Pc("LENOVO", "20L5S0RU00", machineType: "20L5")));
    }

    [Fact]
    public void Without_a_key_this_PC_is_searched_by_model_name()
    {
        Assert.Equal("Surface Laptop 5", FinderHelpers.ThisPcQuery(Pc("Microsoft Corporation", "Surface  Laptop 5")));
        Assert.Equal("HP ProBook", FinderHelpers.ThisPcQuery(Pc("HP", "HP ProBook", board: " ")));
        Assert.Null(FinderHelpers.ThisPcQuery(Pc("To Be Filled By O.E.M.")));
    }

    [Fact]
    public void A_model_is_this_PC_when_its_key_or_an_alias_matches()
    {
        var model = new ModelMatch("lenovo", "Lenovo", "ThinkPad T480", "20L5") { Aliases = ["20L6"] };

        Assert.True(FinderHelpers.IsThisPc(model, "20l5"));
        Assert.True(FinderHelpers.IsThisPc(model, "20L6"));
        Assert.False(FinderHelpers.IsThisPc(model, "20L7"));
        Assert.False(FinderHelpers.IsThisPc(model, null));
    }

    private static readonly CatalogOs[] Options =
    [
        new("11-24h2", "Windows 11, version 24H2", true, 26100),
        new("11-23h2", "Windows 11, version 23H2", true, 22631),
        new("10-22h2", "Windows 10, version 22H2", false, 19045),
        new("10-21h2", "Windows 10, version 21H2", false, 19044),
        new("10-1809", "Windows 10, version 1809", false, 17763),
    ];

    [Theory]
    [InlineData(19045, "10-22h2")]
    [InlineData(19041, "10-1809")]
    [InlineData(17134, "10-1809")]
    [InlineData(22621, "11-23h2")]
    [InlineData(26200, "11-24h2")]
    [InlineData(22631, "11-23h2")]
    public void The_Windows_version_matches_this_PC(int build, string expected) =>
        Assert.Equal(expected, FinderHelpers.PickOs(Options, build)?.Id);

    [Fact]
    public void Without_a_build_the_newest_Windows_comes_first()
    {
        Assert.Equal("11-24h2", FinderHelpers.PickOs(Options, null)?.Id);
        Assert.Null(FinderHelpers.PickOs([], 19045));
    }

    [Fact]
    public void A_PC_whose_Windows_has_no_catalog_gets_the_newest()
    {
        CatalogOs[] onlyWindows11 = [new("11", "Windows 11", true, 22000)];

        Assert.Equal("11", FinderHelpers.PickOs(onlyWindows11, 19045)?.Id);
    }
}
