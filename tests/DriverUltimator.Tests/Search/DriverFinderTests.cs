using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.Search;

public class DriverFinderTests
{
    private static DriverOffer Driver(string title) => new()
    {
        SourceId = "mucatalog",
        SourceName = "Microsoft Update Catalog",
        Title = title,
        Version = "1.0",
        Install = new InstallSpec { Method = InstallMethod.InfCab },
    };

    private sealed class FakeCatalog(string id, Func<string, IReadOnlyList<ModelMatch>> find) : IModelCatalog
    {
        public List<string> Queries { get; } = [];

        public string Id => id;

        public string DisplayName => id + " catalog";

        public Task<IReadOnlyList<ModelMatch>> FindModelsAsync(string query, int limit, CancellationToken ct)
        {
            Queries.Add(query);
            return Task.FromResult(find(query));
        }

        public Task<IReadOnlyList<CatalogOs>> GetOsOptionsAsync(ModelMatch model, CancellationToken ct) => Task.FromResult<IReadOnlyList<CatalogOs>>([]);

        public Task<IReadOnlyList<DriverOffer>> GetDriversAsync(ModelMatch model, CatalogOs os, IProgress<string>? status, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DriverOffer>>([]);
    }

    private sealed class FakeSearch(Func<string, IReadOnlyList<DriverOffer>> search) : IDriverSearch
    {
        public string Id => "mucatalog";

        public string DisplayName => "Microsoft Update Catalog";

        public Task<IReadOnlyList<DriverOffer>> SearchAsync(string query, int limit, IProgress<string>? status, CancellationToken ct) =>
            Task.FromResult(search(query));
    }

    [Fact]
    public async Task Models_and_drivers_come_back_together_with_a_report_per_source()
    {
        var hp = new FakeCatalog("hp", q => [new ModelMatch("hp", "HP", "HP EliteBook 840 G5 Notebook PC", "83B2")]);
        var dell = new FakeCatalog("dell", _ => []);
        var finder = new DriverFinder([hp, dell], new FakeSearch(_ => [Driver("Intel - Net - 23.110.0.5")]), new ListLog());

        var result = await finder.SearchAsync("EliteBook 840 G5", null, CancellationToken.None);

        Assert.Equal("83B2", Assert.Single(result.Models).Key);
        Assert.Single(result.Drivers);
        Assert.Equal(["hp", "dell", "mucatalog"], result.Sources.Select(s => s.SourceId));
        Assert.All(result.Sources, s => Assert.True(s.Succeeded));
    }

    [Fact]
    public async Task A_failing_catalog_is_reported_and_the_others_still_answer()
    {
        var broken = new FakeCatalog("dell", _ => throw new HttpRequestException("Dell is down"));
        var hp = new FakeCatalog("hp", _ => [new ModelMatch("hp", "HP", "HP ProBook 450 G8 Notebook PC", "8723")]);
        var log = new ListLog();
        var finder = new DriverFinder([broken, hp], null, log);

        var result = await finder.SearchAsync("ProBook 450", null, CancellationToken.None);

        Assert.Single(result.Models);
        var failed = Assert.Single(result.Sources, s => !s.Succeeded);
        Assert.Equal("dell", failed.SourceId);
        Assert.Contains("Dell is down", failed.Error, StringComparison.Ordinal);
        Assert.Contains(log.Lines, l => l.StartsWith("ERROR Search in dell failed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("hp")]
    public async Task Too_short_a_query_asks_nobody(string query)
    {
        var hp = new FakeCatalog("hp", _ => throw new InvalidOperationException("should not be asked"));
        var finder = new DriverFinder([hp], null, new ListLog());

        var result = await finder.SearchAsync(query, null, CancellationToken.None);

        Assert.Empty(result.Models);
        Assert.Empty(result.Sources);
        Assert.Empty(hp.Queries);
    }

    [Fact]
    public async Task Pasted_white_space_is_folded_before_searching()
    {
        var hp = new FakeCatalog("hp", _ => []);
        var finder = new DriverFinder([hp], null, new ListLog());

        var result = await finder.SearchAsync("  EliteBook\t 840   G5 \n", null, CancellationToken.None);

        Assert.Equal("EliteBook 840 G5", result.Query);
        Assert.Equal("EliteBook 840 G5", Assert.Single(hp.Queries));
    }

    [Fact]
    public async Task A_screen_size_the_catalog_does_not_list_is_dropped_when_nothing_matches()
    {
        var dell = new FakeCatalog("dell", q => q == "XPS 9310" ? [new ModelMatch("dell", "Dell", "XPS Notebook 9310", "0A43")] : []);
        var finder = new DriverFinder([dell], null, new ListLog());

        var result = await finder.SearchAsync("XPS 13 9310", null, CancellationToken.None);

        Assert.Equal("0A43", Assert.Single(result.Models).Key);
        Assert.Equal(["XPS 13 9310", "XPS 9310"], dell.Queries);
    }

    [Theory]
    [InlineData("XPS 13 9310", "XPS 9310")]
    [InlineData("ThinkPad X1 Carbon Gen 7", "ThinkPad X1 Carbon Gen")]
    [InlineData("EliteBook 840 G5", null)]
    [InlineData("15 7", null)]
    public void Screen_sizes_are_the_short_numbers(string query, string? expected) =>
        Assert.Equal(expected, DriverFinder.WithoutScreenSizes(query));

    [Fact]
    public void A_model_is_listed_by_the_catalog_that_found_it()
    {
        var hp = new FakeCatalog("hp", _ => []);
        var lenovo = new FakeCatalog("lenovo", _ => []);
        var finder = new DriverFinder([hp, lenovo], null, new ListLog());

        Assert.Same(lenovo, finder.CatalogFor(new ModelMatch("lenovo", "Lenovo", "ThinkPad T480", "20L5")));
        Assert.Null(finder.CatalogFor(new ModelMatch("dell", "Dell", "Latitude 7420", "0A20")));
    }
}
