using DriverUltimator.App.ViewModels;
using DriverUltimator.Core.Search;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.App;

public class FindViewModelTests
{
    private static (FindViewModel Vm, FakeCatalog Catalog, FakeMachine Machine) Create(bool mainBusy = false, params ModelMatch[] models)
    {
        var machine = new FakeMachine();
        var catalog = new FakeCatalog(models.Length == 0 ? [AppTest.EliteBook840, AppTest.ProBook] : models)
        {
            Drivers = [AppTest.Offer("Intel WLAN Driver"), AppTest.Offer("Intel Bluetooth Driver"), AppTest.Offer("System BIOS", firmware: true)],
        };
        var finder = new DriverFinder([catalog], null, new ListLog());
        var vm = new FindViewModel(AppTest.Services(machine, finder), finder, new ListLog(), isDemo: false, () => mainBusy);
        return (vm, catalog, machine);
    }

    /// <summary>Points the save folder at a temporary folder, so nothing lands in Downloads.</summary>
    private static async Task UseFolder(FindViewModel vm, TempDir dir)
    {
        vm.PickFolder = () => Task.FromResult<string?>(dir.Path);
        await vm.ChangeFolderCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task A_search_lists_the_models_that_match_and_the_sources_searched()
    {
        var (vm, _, _) = Create();

        await vm.SearchAsync("EliteBook");

        Assert.Equal(FindStage.Search, vm.Stage);
        Assert.False(vm.IsWorking);
        Assert.False(vm.ShowIntro);
        Assert.Equal("PC models", Assert.IsType<GroupHeaderViewModel>(vm.Items[0]).Title);
        Assert.Equal(AppTest.EliteBook840.Name, Assert.Single(vm.Items.OfType<ModelResultViewModel>()).Name);
        Assert.Equal("Sources searched", vm.Items.OfType<SourcesFooterViewModel>().Single().Title);
        Assert.True(vm.SearchIsPrimary);
    }

    [Fact]
    public async Task A_query_that_is_too_short_asks_for_more_and_searches_nothing()
    {
        var (vm, catalog, _) = Create();

        await vm.SearchAsync(" g5 ");

        Assert.Empty(catalog.Queries);
        Assert.True(vm.SaveSummaryIsWarning);
        Assert.StartsWith("Type at least 3", vm.SaveSummary, StringComparison.Ordinal);
        Assert.True(vm.ShowIntro);
    }

    [Fact]
    public async Task Search_for_this_PC_opens_its_model_found_by_name()
    {
        var (vm, catalog, _) = Create();
        await vm.EnsureThisPcAsync();

        await vm.SearchThisPcCommand.ExecuteAsync(null);

        Assert.Equal(["HP EliteBook 840 G5"], catalog.Queries);
        Assert.Equal("HP EliteBook 840 G5", vm.Query);
        Assert.Equal(FindStage.Model, vm.Stage);
        Assert.Equal(AppTest.EliteBook840.Name, vm.Headline);
        Assert.StartsWith("This PC.", vm.Support, StringComparison.Ordinal);
        Assert.Equal("Windows 10, version 22H2", vm.SelectedOs?.Display);
    }

    [Fact]
    public async Task Search_for_this_PC_falls_back_to_the_key_when_the_name_finds_nothing()
    {
        var (vm, catalog, _) = Create();
        catalog.MatchNames = false;
        await vm.EnsureThisPcAsync();

        await vm.SearchThisPcCommand.ExecuteAsync(null);

        Assert.Equal(["HP EliteBook 840 G5", "83B2"], catalog.Queries);
        Assert.Equal(FindStage.Model, vm.Stage);
        Assert.Equal(AppTest.EliteBook840.Name, vm.Headline);
    }

    [Fact]
    public async Task Search_for_this_PC_picks_its_own_name_among_models_that_share_a_key()
    {
        var (vm, catalog, _) = Create(models: [AppTest.EliteBook850, AppTest.EliteBook840]);
        catalog.MatchNames = false;
        await vm.EnsureThisPcAsync();

        await vm.SearchThisPcCommand.ExecuteAsync(null);

        Assert.Equal(FindStage.Model, vm.Stage);
        Assert.Equal(AppTest.EliteBook840.Name, vm.Headline);
    }

    [Fact]
    public async Task When_neither_name_nor_key_finds_this_PC_the_note_quotes_what_was_searched()
    {
        var (vm, _, _) = Create(models: [AppTest.ProBook]);
        await vm.EnsureThisPcAsync();

        await vm.SearchThisPcCommand.ExecuteAsync(null);

        Assert.Equal(FindStage.Search, vm.Stage);
        var note = Assert.Single(vm.Items.OfType<FindNote>());
        Assert.Contains("\u201CHP EliteBook 840 G5\u201D", note.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_selects_its_drivers_but_never_firmware()
    {
        var (vm, _, _) = Create();
        await vm.SearchAsync("EliteBook");

        await vm.OpenFirstModelAsync();

        var rows = vm.Items.OfType<FoundDriverViewModel>().ToList();
        Assert.Equal(3, rows.Count);
        Assert.False(rows.Single(r => r.Offer.IsFirmware).IsSelected);
        Assert.Equal(2, vm.SelectedCount);
        Assert.Equal("Download 2 drivers", vm.ActionText);
        Assert.False(vm.SearchIsPrimary);
        Assert.Contains(vm.Items.OfType<GroupHeaderViewModel>(), h => h.Title == "Firmware and BIOS");
    }

    [Fact]
    public async Task Firmware_a_catalog_files_as_a_driver_is_grouped_as_firmware_and_never_selected()
    {
        var (vm, catalog, _) = Create();
        catalog.Drivers = [AppTest.Offer("Intel WLAN Driver"), AppTest.Offer("Intel Management Engine Firmware")];
        await vm.SearchAsync("EliteBook");
        await vm.OpenFirstModelAsync();

        vm.SelectAllDriversCommand.Execute(null);

        var me = vm.Items.OfType<FoundDriverViewModel>().Single(r => r.Title == "Intel Management Engine Firmware");
        Assert.False(me.IsSelected);
        Assert.Equal(1, vm.SelectedCount);
        Assert.Contains(vm.Items.OfType<GroupHeaderViewModel>(), h => h.Title == "Firmware and BIOS");
    }

    [Fact]
    public async Task Download_saves_the_selected_drivers_and_says_where()
    {
        using var dir = new TempDir();
        var (vm, _, machine) = Create();
        await vm.SearchAsync("EliteBook");
        await vm.OpenFirstModelAsync();
        await UseFolder(vm, dir);

        await vm.DownloadCommand.ExecuteAsync(null);

        Assert.False(vm.IsSaving);
        Assert.Equal(2, machine.Downloads);
        Assert.False(vm.SaveSummaryIsWarning);
        Assert.StartsWith("Saved 2 drivers to ", vm.SaveSummary, StringComparison.Ordinal);
        Assert.True(vm.CanOpenFolder);
        var rows = vm.Items.OfType<FoundDriverViewModel>().ToList();
        Assert.All(rows.Where(r => r.IsSelected), r => Assert.Equal("Saved", r.StatusText));
        Assert.Null(rows.Single(r => r.Offer.IsFirmware).StatusText);
        Assert.All(rows, r => Assert.True(r.CanSelect));
        Assert.Equal(2, Directory.GetFiles(dir.Path).Length);
    }

    [Fact]
    public async Task Stop_ends_the_download_and_unlocks_the_page()
    {
        using var dir = new TempDir();
        var (vm, _, machine) = Create();
        await vm.SearchAsync("EliteBook");
        await vm.OpenFirstModelAsync();
        await UseFolder(vm, dir);
        machine.HoldDownloads();

        var saving = vm.DownloadCommand.ExecuteAsync(null);
        await machine.DownloadStarted.Task;

        Assert.True(vm.IsSaving);
        Assert.Equal("Stop", vm.ActionText);
        Assert.False(vm.CanChangeFolder);
        Assert.False(vm.SearchCommand.CanExecute(null));
        Assert.False(vm.SearchThisPcCommand.CanExecute(null));
        Assert.All(vm.Items.OfType<FoundDriverViewModel>(), r => Assert.False(r.CanSelect));

        await vm.DownloadCommand.ExecuteAsync(null);
        await saving;

        Assert.False(vm.IsSaving);
        Assert.Equal(1, machine.Downloads);
        Assert.StartsWith("Stopped.", vm.SaveSummary, StringComparison.Ordinal);
        Assert.True(vm.SearchCommand.CanExecute(null));
        Assert.All(vm.Items.OfType<FoundDriverViewModel>(), r => Assert.Null(r.StatusText));
        Assert.All(vm.Items.OfType<FoundDriverViewModel>(), r => Assert.True(r.CanSelect));
        Assert.Equal("Download 2 drivers", vm.ActionText);
    }

    [Fact]
    public async Task Download_waits_while_This_PC_is_scanning_or_installing()
    {
        var (vm, _, machine) = Create(mainBusy: true);
        await vm.SearchAsync("EliteBook");
        await vm.OpenFirstModelAsync();

        await vm.DownloadCommand.ExecuteAsync(null);

        Assert.Equal(0, machine.Downloads);
        Assert.False(vm.IsSaving);
        Assert.True(vm.SaveSummaryIsWarning);
        Assert.Contains("This PC", vm.SaveSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task All_results_goes_back_to_the_search_list()
    {
        var (vm, _, _) = Create();
        await vm.SearchAsync("EliteBook");
        var results = vm.Items.ToList();
        await vm.OpenFirstModelAsync();

        vm.BackToResultsCommand.Execute(null);

        Assert.Equal(FindStage.Search, vm.Stage);
        Assert.Equal(results, vm.Items);
        Assert.False(vm.HasDrivers);
        Assert.False(vm.HasOsOptions);
    }

    [Fact]
    public async Task A_driver_list_that_arrives_after_All_results_is_dropped()
    {
        var (vm, catalog, _) = Create();
        await vm.SearchAsync("EliteBook");
        var results = vm.Items.ToList();
        catalog.HoldDrivers();
        var opening = vm.OpenFirstModelAsync();
        await catalog.DriversRequested.Task;

        vm.BackToResultsCommand.Execute(null);
        catalog.ReleaseDrivers();
        await opening;

        Assert.Equal(FindStage.Search, vm.Stage);
        Assert.Equal(results, vm.Items);
        Assert.False(vm.HasDrivers);
        Assert.False(vm.IsWorking);
    }
}
