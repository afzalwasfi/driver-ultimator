using DriverUltimator.Core.Search;

namespace DriverUltimator.Tests.Search;

public class ModelSearchTests
{
    private static readonly ModelEntry EliteBook840G5 = new("83B2",
    [
        "HP EliteBook 850 G5 Notebook PC",
        "HP ZBook 15u G5 Mobile Workstation",
        "HP ZBook 14u G5 Mobile Workstation",
        "HP EliteBook 840 G5 Notebook PC",
        "HP EliteBook 846 G5 Notebook PC",
    ]);

    private static readonly ModelEntry EliteBook840G5Healthcare = new("845D", ["HP EliteBook 840 G5 Healthcare Edition Notebook PC"]);

    private static IReadOnlyList<ModelMatch> Find(string query, params ModelEntry[] models) =>
        ModelSearch.Find(models, query, 10, "hp", "HP");

    [Theory]
    [InlineData("EliteBook 840 G5")]
    [InlineData("840 G5 EliteBook")]
    [InlineData("elitebook 840g5")]
    [InlineData("EliteBook-840/G5")]
    [InlineData("  ELITEBOOK   840  g5 ")]
    [InlineData("EliteBook840G5")]
    public void Word_order_case_and_punctuation_do_not_matter(string query)
    {
        var match = Assert.Single(Find(query, EliteBook840G5));

        Assert.Equal("HP EliteBook 840 G5 Notebook PC", match.Name);
        Assert.Equal("83B2", match.Key);
        Assert.Equal("hp", match.CatalogId);
        Assert.Equal("HP", match.Vendor);
    }

    [Fact]
    public void The_name_that_matched_is_shown_and_the_others_become_aliases()
    {
        var match = Assert.Single(Find("elitebook 840", EliteBook840G5));

        Assert.Equal("HP EliteBook 840 G5 Notebook PC", match.Name);
        Assert.Equal(4, match.Aliases.Count);
        Assert.Contains("HP EliteBook 850 G5 Notebook PC", match.Aliases);
        Assert.DoesNotContain(match.Name, match.Aliases);
    }

    [Fact]
    public void Every_word_must_appear_in_the_same_name()
    {
        // "ZBook" is one alias and "840" another; no single name has both.
        Assert.Empty(Find("zbook 840", EliteBook840G5));
    }

    [Fact]
    public void Key_search_finds_the_model_under_its_first_name()
    {
        var match = Assert.Single(Find("83b2", EliteBook840G5, EliteBook840G5Healthcare));

        Assert.Equal("HP EliteBook 850 G5 Notebook PC", match.Name);
    }

    [Fact]
    public void Key_matches_as_a_whole_word_only() =>
        Assert.Empty(Find("83b", EliteBook840G5));

    [Fact]
    public void Exact_key_match_comes_first()
    {
        var named = new ModelEntry("1111", ["Model 8A77"]);
        var keyed = new ModelEntry("8A77", ["HP ProBook 450 G8 Notebook PC"]);

        var matches = Find("8a77", named, keyed);

        Assert.Equal(["8A77", "1111"], matches.Select(m => m.Key));
    }

    [Fact]
    public void Whole_words_rank_above_word_starts_which_rank_above_matches_inside_a_word()
    {
        var inside = new ModelEntry("C", ["HP ProBook X450"]);
        var start = new ModelEntry("B", ["HP ProBook 4500"]);
        var whole = new ModelEntry("A", ["HP ProBook 450 G8 Notebook PC with a long name"]);

        var matches = Find("probook 450", inside, start, whole);

        Assert.Equal(["A", "B", "C"], matches.Select(m => m.Key));
    }

    [Fact]
    public void Shorter_names_come_first_then_keys_in_order()
    {
        var other450 = new ModelEntry("87E1", ["HP ProBook 450 G8 Notebook PC"]);
        var same450 = new ModelEntry("8A77", ["HP ProBook 450 G8 Notebook PC"]);

        Assert.Equal(["83B2", "845D"], Find("EliteBook 840 G5", EliteBook840G5Healthcare, EliteBook840G5).Select(m => m.Key));
        Assert.Equal(["87E1", "8A77"], Find("ProBook 450 G8", same450, other450).Select(m => m.Key));
    }

    [Fact]
    public void Extra_words_match_without_being_shown()
    {
        var latitude = new ModelEntry("0A37", ["Latitude 7420"], ["Latitude", "Dell"]);

        var match = Assert.Single(ModelSearch.Find([latitude], "Dell Latitude 7420", 10, "dell", "Dell"));

        Assert.Equal("Latitude 7420", match.Name);
        Assert.Empty(match.Aliases);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  -/ ")]
    [InlineData("EliteBook 999")]
    public void Nothing_is_found_for_an_empty_or_unknown_query(string query) =>
        Assert.Empty(Find(query, EliteBook840G5, EliteBook840G5Healthcare));

    [Fact]
    public void Results_stop_at_the_limit()
    {
        Assert.Single(ModelSearch.Find([EliteBook840G5, EliteBook840G5Healthcare], "840", 1, "hp", "HP"));
        Assert.Empty(ModelSearch.Find([EliteBook840G5], "840", 0, "hp", "HP"));
    }
}
