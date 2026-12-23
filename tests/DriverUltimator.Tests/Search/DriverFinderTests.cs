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

    /// <summary>A catalog that never answers and ignores cancellation, like a stuck parse.</summary>
    private sealed class StuckCatalog : IModelCatalog
    {
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<IReadOnlyList<ModelMatch>> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id => "stuck";

        public string DisplayName => "Stuck catalog";

        public Task<IReadOnlyList<ModelMatch>> FindModelsAsync(string query, int limit, CancellationToken ct)
        {
            Asked.TrySetResult();
            return Answer.Task;
        }

        public Task<IReadOnlyList<CatalogOs>> GetOsOptionsAsync(ModelMatch model, CancellationToken ct) => Task.FromResult<IReadOnlyList<CatalogOs>>([]);

        public Task<IReadOnlyList<DriverOffer>> GetDriversAsync(ModelMatch model, CatalogOs os, IProgress<string>? status, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DriverOffer>>([]);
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
    [InlineData("XPS 13.3 9310", "XPS 9310")]
    [InlineData("Inspiron 15,6 5502", "Inspiron 5502")]
    [InlineData("Spectre 14\" x360", "Spectre x360")]
    [InlineData("Inspiron 15-inch 3511", "Inspiron 3511")]
    [InlineData("Pavilion 13in x360", "Pavilion x360")]
    [InlineData("Pavilion All in One 24", "Pavilion All in One")]
    [InlineData("EliteBook 840 G5 14\u201D", "EliteBook 840 G5")]
    [InlineData(@"PCI\VEN_8086&DEV_9D71&REV_21", null)]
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

    [Theory]
    [InlineData("pci\\ven_8086&amp;dev_9d71", "pci\\ven_8086&dev_9d71")]
    [InlineData("PCI\\VEN_8086&AMP;DEV_9D71", "PCI\\VEN_8086&DEV_9D71")]
    [InlineData("Elite\u200BBook\u00A0840\uFEFF G5", "EliteBook 840 G5")]
    [InlineData("\uFF25\uFF4C\uFF49\uFF54\uFF45\uFF22\uFF4F\uFF4F\uFF4B\u3000\uFF18\uFF14\uFF10", "EliteBook 840")]
    [InlineData("ThinkPad\u2122 X1 Carbon", "ThinkPad X1 Carbon")]
    [InlineData("EliteBook 840 g5", "EliteBook 840 g5")]
    public void Pasted_text_is_cleaned_without_changing_its_case(string query, string expected) =>
        Assert.Equal(expected, DriverFinder.Normalize(query));

    [Theory]
    [InlineData("a.b")]
    [InlineData("\u200B\u200Bhp")]
    [InlineData("&amp;&amp;")]
    public async Task A_query_with_fewer_than_three_letters_or_digits_asks_nobody(string query)
    {
        var hp = new FakeCatalog("hp", _ => throw new InvalidOperationException("should not be asked"));
        var finder = new DriverFinder([hp], null, new ListLog());

        var result = await finder.SearchAsync(query, null, CancellationToken.None);

        Assert.Empty(result.Sources);
        Assert.Empty(hp.Queries);
    }

    [Fact]
    public async Task Cancelling_returns_at_once_even_when_a_catalog_ignores_it()
    {
        var stuck = new StuckCatalog();
        var finder = new DriverFinder([stuck], null, new ListLog());
        using var cts = new CancellationTokenSource();

        var search = finder.SearchAsync("EliteBook 840 G5", null, cts.Token);
        await stuck.Asked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        stuck.Answer.SetResult([]);
    }

    [Fact]
    public async Task A_catalog_that_times_out_says_so_in_words()
    {
        var slow = new FakeCatalog("dell", _ => throw new TaskCanceledException("A task was canceled."));
        var finder = new DriverFinder([slow], null, new ListLog());

        var result = await finder.SearchAsync("Latitude 7420", null, CancellationToken.None);

        var failed = Assert.Single(result.Sources);
        Assert.False(failed.Succeeded);
        Assert.Contains("in time", failed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_network_failure_names_its_cause()
    {
        var offline = new FakeCatalog("hp", _ => throw new HttpRequestException(
            "An error occurred while sending the request.", new System.Net.Sockets.SocketException(11001)));
        var finder = new DriverFinder([offline], null, new ListLog());

        var result = await finder.SearchAsync("EliteBook 840", null, CancellationToken.None);

        var failed = Assert.Single(result.Sources);
        Assert.Contains("internet connection", failed.Error, StringComparison.Ordinal);
        Assert.Contains(new System.Net.Sockets.SocketException(11001).Message, failed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repeated_models_and_drivers_are_listed_once_and_counted_once()
    {
        var model = new ModelMatch("hp", "HP", "HP EliteBook 840 G5 Notebook PC", "83B2");
        var hp = new FakeCatalog("hp", _ => [model, model with { }, model with { Key = "83b2" }]);
        var driver = Driver("Intel - Net - 23.110.0.5") with
        {
            Download = new DownloadSpec { Url = new Uri("https://catalog.s.download.windowsupdate.com/d/a.cab"), FileName = "a.cab" },
        };
        var finder = new DriverFinder([hp], new FakeSearch(_ => [driver, driver with { Title = "Intel - Net - 23.110.0.5 (again)" }]), new ListLog());

        var result = await finder.SearchAsync("EliteBook 840 G5", null, CancellationToken.None);

        Assert.Single(result.Models);
        Assert.Single(result.Drivers);
        Assert.Equal([1, 1], result.Sources.Select(s => s.OfferCount));
    }

    [Fact]
    public async Task A_catalog_cannot_list_more_than_its_share()
    {
        var hp = new FakeCatalog("hp", _ => [.. Enumerable.Range(0, 30).Select(i => new ModelMatch("hp", "HP", $"HP Model {i}", $"K{i}"))]);
        var finder = new DriverFinder([hp], null, new ListLog());

        var result = await finder.SearchAsync("HP Model", null, CancellationToken.None);

        Assert.Equal(DriverFinder.ModelsPerCatalog, result.Models.Count);
        Assert.Equal(DriverFinder.ModelsPerCatalog, Assert.Single(result.Sources).OfferCount);
    }

    [Fact]
    public async Task A_model_whose_key_or_name_is_the_query_comes_before_other_catalogs_loose_matches()
    {
        var dell = new FakeCatalog("dell", _ => [new ModelMatch("dell", "Dell", "Latitude 3330", "0B10")]);
        var lenovo = new FakeCatalog("lenovo", _ => [new ModelMatch("lenovo", "Lenovo", "IdeaPad 330", "81DE"), new ModelMatch("lenovo", "Lenovo", "IdeaPad 330-15IKB", "81DC")]);
        var hp = new FakeCatalog("hp", _ => [new ModelMatch("hp", "HP", "HP 330 G1", "8330") { Aliases = ["IdeaPad 330"] }]);
        var finder = new DriverFinder([dell, lenovo, hp], null, new ListLog());

        var result = await finder.SearchAsync("ideapad 330", null, CancellationToken.None);

        Assert.Equal(["81DE", "8330", "0B10", "81DC"], result.Models.Select(m => m.Key));
    }
}
