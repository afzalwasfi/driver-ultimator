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
    [InlineData("NUL.txt", "NUL drivers.txt")]
    [InlineData("con .txt", "con drivers.txt")]
    [InlineData("aux...", "aux drivers")]
    [InlineData("LPT\u00B9", "LPT\u00B9 drivers")]
    [InlineData("CONIN$", "CONIN$ drivers")]
    [InlineData("Console", "Console")]
    [InlineData("EliteBook\u00A0\u00A0840\u2003G5", "EliteBook 840 G5")]
    [InlineData("Elite\u200BBook\uFEFF 840", "EliteBook 840")]
    [InlineData("...", "Drivers")]
    public void Folder_names_are_safe_on_Windows(string? text, string expected) =>
        Assert.Equal(expected, FinderHelpers.FolderNameFor(text));

    [Fact]
    public void A_reserved_name_keeps_its_suffix_when_the_name_is_long()
    {
        var name = FinderHelpers.FolderNameFor("NUL." + new string('x', 70));

        Assert.StartsWith("NUL drivers.", name, StringComparison.Ordinal);
        Assert.Equal(60, name.Length);
    }

    [Fact]
    public void Long_folder_names_are_not_cut_inside_a_character()
    {
        // The emoji is two UTF-16 units at positions 59 and 60; cutting at 60 would keep half of it.
        var name = FinderHelpers.FolderNameFor(new string('a', 59) + "\U0001F4BB tail");

        Assert.Equal(new string('a', 59), name);
        Assert.False(char.IsHighSurrogate(name[^1]));
    }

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

    [Theory]
    [InlineData("Not Specified")]
    [InlineData("N/A")]
    [InlineData("0000")]
    [InlineData("Unknown")]
    public void A_placeholder_key_falls_back_to_the_model_name(string sku) =>
        Assert.Equal("Latitude 7420", FinderHelpers.ThisPcQuery(Pc("Dell Inc.", "Latitude 7420", sku: sku)));

    [Fact]
    public void A_model_name_too_short_to_search_is_not_offered() =>
        Assert.Null(FinderHelpers.ThisPcQuery(Pc("Acme", " X1 ")));

    [Fact]
    public void A_key_only_makes_a_model_this_PC_in_its_own_makers_catalog()
    {
        var dell = Pc("Dell Inc.", "Latitude 7420", sku: "0A20");
        var hpModel = new ModelMatch("hp", "HP", "HP ZBook Firefly 14 G7", "0A20");
        var dellModel = new ModelMatch("dell", "Dell", "Latitude 7420", "0A20");

        Assert.False(FinderHelpers.IsThisPc(hpModel, "0A20", dell));
        Assert.True(FinderHelpers.IsThisPc(dellModel, "0A20", dell));
        Assert.True(FinderHelpers.IsThisPc(new ModelMatch("dell", "Dell", "Latitude 7420", "0A21") { Aliases = ["0A20"] }, "0A20", dell));
        Assert.Equal("dell", FinderHelpers.CatalogIdFor(dell));
        Assert.Null(FinderHelpers.CatalogIdFor(Pc("Microsoft Corporation")));
    }

    [Fact]
    public void A_model_is_this_PC_when_it_was_found_by_this_PC_name()
    {
        var model = new ModelMatch("hp", "HP", "HP ProBook 450 G8 Notebook PC", "8723");

        Assert.True(FinderHelpers.IsThisPc(model, "HP ProBook 450 G8 Notebook PC"));
        Assert.True(FinderHelpers.IsThisPc(model, "hp probook 450 g8 notebook pc"));
        Assert.False(FinderHelpers.IsThisPc(model, "HP ProBook 450 G8"));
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
    [InlineData(26100, "11-24h2")]
    [InlineData(27000, "11-24h2")]
    [InlineData(22000, "11-23h2")]
    [InlineData(20348, "10-22h2")]
    [InlineData(25398, "11-23h2")]
    [InlineData(9600, "10-1809")]
    public void The_Windows_version_matches_this_PC(int build, string expected) =>
        Assert.Equal(expected, FinderHelpers.PickOs(Options, build)?.Id);

    [Fact]
    public void Without_a_build_the_newest_Windows_comes_first()
    {
        Assert.Equal("11-24h2", FinderHelpers.PickOs(Options, null)?.Id);
        Assert.Null(FinderHelpers.PickOs([], 19045));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void An_unknown_build_gets_the_newest_Windows(int build) =>
        Assert.Equal("11-24h2", FinderHelpers.PickOs(Options, build)?.Id);

    [Fact]
    public void Windows_11_25H2_gets_its_own_catalog_when_there_is_one()
    {
        CatalogOs[] options = [new("11-25h2", "Windows 11, version 25H2", true, 26200), .. Options];

        Assert.Equal("11-25h2", FinderHelpers.PickOs(options, 26200)?.Id);
        Assert.Equal("11-24h2", FinderHelpers.PickOs(options, 26100)?.Id);
    }

    [Fact]
    public void A_PC_whose_Windows_has_no_catalog_gets_the_newest()
    {
        CatalogOs[] onlyWindows11 = [new("11", "Windows 11", true, 22000)];

        Assert.Equal("11", FinderHelpers.PickOs(onlyWindows11, 19045)?.Id);
    }
}
