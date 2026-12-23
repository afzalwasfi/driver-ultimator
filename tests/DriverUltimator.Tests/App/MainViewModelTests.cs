using DriverUltimator.App.ViewModels;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Search;
using DriverUltimator.Tests.Sources.Windows;

namespace DriverUltimator.Tests.App;

public class MainViewModelTests
{
    /// <summary>
    /// A PC with two devices, one of them with an update, and Find drivers available. With
    /// <paramref name="upToDate"/>, only the device without an update.
    /// </summary>
    private static (MainViewModel Vm, FakeMachine Machine) Create(bool canInstall = true, bool upToDate = false)
    {
        var machine = new FakeMachine
        {
            CanInstall = canInstall,
            IsElevated = canInstall,
            Devices = upToDate
                ? [AppTest.Device("audio", "Conexant Audio")]
                : [AppTest.Device("wifi", "Intel Wireless-AC 8265"), AppTest.Device("audio", "Conexant Audio")],
        };
        var finder = new DriverFinder([new FakeCatalog(AppTest.EliteBook840)], null, new ListLog());
        var source = upToDate ? new FakeSource() : new FakeSource(AppTest.Offer("Intel WLAN Driver", "wifi"));
        var services = AppTest.Services(machine, finder, source);
        return (new MainViewModel(services, null, new ListLog(), AppTest.Settings(), isDemo: false), machine);
    }

    /// <summary>
    /// Installs and waits. Before it sums up, the view model lets queued progress land on the UI
    /// dispatcher, which a test thread pumps.
    /// </summary>
    private static async Task InstallAndWait(MainViewModel vm)
    {
        UiThread.EnsureRunning();
        await vm.InstallAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_scan_selects_the_fixes_and_offers_to_install_them()
    {
        var (vm, _) = Create();

        await vm.ScanAsync();

        Assert.Equal(AppPhase.Results, vm.Phase);
        Assert.Equal("1 driver needs attention", vm.Headline);
        Assert.Equal("Install 1 update", vm.PrimaryText);
        Assert.Equal("Scan again", vm.SecondaryText);
        Assert.StartsWith("Checked 2 devices against official sources", vm.Support, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_device_is_counted_in_the_singular()
    {
        var (vm, _) = Create(upToDate: true);

        await vm.ScanAsync();

        Assert.Equal("Your drivers are up to date", vm.Headline);
        Assert.DoesNotContain("1 devices", vm.Support, StringComparison.Ordinal);
        Assert.Contains("1 device", vm.Support, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_is_installed_while_Find_drivers_is_saving()
    {
        var (vm, _) = Create();
        await vm.ScanAsync();
        vm.Find!.IsSaving = true;

        await vm.InstallAsync();

        Assert.Equal(AppPhase.Results, vm.Phase);
        Assert.Equal("Drivers are still downloading in Find drivers", vm.ErrorTitle);
    }

    [Fact]
    public async Task Ctrl_I_is_ignored_on_the_Find_drivers_page()
    {
        var (vm, _) = Create();
        await vm.ScanAsync();
        vm.ShowFindCommand.Execute(null);

        vm.InstallShortcutCommand.Execute(null);

        Assert.Equal(AppPhase.Results, vm.Phase);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task Ctrl_I_while_Find_drivers_is_saving_says_why_nothing_installed()
    {
        var (vm, _) = Create();
        await vm.ScanAsync();
        vm.Find!.IsSaving = true;

        vm.InstallShortcutCommand.Execute(null);

        Assert.Equal(AppPhase.Results, vm.Phase);
        Assert.Equal("Drivers are still downloading in Find drivers", vm.ErrorTitle);
    }

    [Fact]
    public async Task Ctrl_I_needs_a_selection()
    {
        var (vm, _) = Create();
        await vm.ScanAsync();
        foreach (var row in vm.Items.OfType<DriverRowViewModel>())
        {
            row.IsSelected = false;
        }

        vm.InstallShortcutCommand.Execute(null);

        Assert.Equal(AppPhase.Results, vm.Phase);
        Assert.Equal("Select updates to install", vm.PrimaryText);
        Assert.False(vm.IsPrimaryEnabled);
    }

    [Fact]
    public async Task F5_is_ignored_on_the_Find_drivers_page_and_scans_on_This_PC()
    {
        var (vm, _) = Create();
        await vm.ScanAsync();
        vm.ShowFindCommand.Execute(null);

        vm.ScanShortcutCommand.Execute(null);
        Assert.Equal(AppPhase.Results, vm.Phase);

        vm.ShowThisPcCommand.Execute(null);
        vm.ScanShortcutCommand.Execute(null);
        Assert.Equal(AppPhase.Scanning, vm.Phase);
        await AppTest.WaitUntil(() => vm.Phase == AppPhase.Results);
    }

    [Fact]
    public void Esc_closes_settings_first_then_leaves_Find_drivers()
    {
        var (vm, _) = Create();
        vm.ShowFindCommand.Execute(null);
        vm.IsSettingsOpen = true;

        vm.CloseOverlayCommand.Execute(null);
        Assert.False(vm.IsSettingsOpen);
        Assert.True(vm.IsFindOpen);

        vm.CloseOverlayCommand.Execute(null);
        Assert.False(vm.IsFindOpen);
    }

    [Fact]
    public void The_administrator_banner_shows_on_This_PC_only()
    {
        var (vm, _) = Create(canInstall: false);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.True(vm.ShowElevationBannerHere);

        vm.ShowFindCommand.Execute(null);
        Assert.True(vm.ShowElevationBanner);
        Assert.False(vm.ShowElevationBannerHere);
        Assert.Contains(nameof(MainViewModel.ShowElevationBannerHere), changed);

        vm.ShowThisPcCommand.Execute(null);
        Assert.True(vm.ShowElevationBannerHere);
    }

    [Fact]
    public async Task The_administrator_banner_hides_when_nothing_needs_installing()
    {
        var (vm, _) = Create(canInstall: false, upToDate: true);

        await vm.ScanAsync();

        Assert.False(vm.ShowElevationBanner);
        Assert.False(vm.ShowElevationBannerHere);
    }

    [Fact]
    public async Task Installing_without_the_rights_says_so_and_keeps_the_results()
    {
        var (vm, _) = Create(canInstall: false);
        await vm.ScanAsync();

        await vm.InstallAsync();

        Assert.Equal(AppPhase.Results, vm.Phase);
        Assert.Equal("Drivers were not installed", vm.ErrorTitle);
        Assert.True(vm.ShowElevationBannerHere);
    }

    [Fact]
    public async Task A_finished_install_offers_a_restart_when_one_is_needed()
    {
        var (vm, machine) = Create();
        machine.InstallResult = o => new InstallResult(o, InstallStage.SucceededRebootRequired, 3010, "Installed. Restart your PC to finish.");
        await vm.ScanAsync();

        await InstallAndWait(vm);

        Assert.Equal(AppPhase.Done, vm.Phase);
        Assert.Equal("1 driver installed", vm.Headline);
        Assert.Equal("Restart now", vm.PrimaryText);
        Assert.Contains(vm.Legend, l => l.Text == "1 needs a restart");
    }

    [Fact]
    public async Task A_driver_that_changed_nothing_says_why_and_is_not_counted_as_not_started()
    {
        const string reason = "Windows added the driver but no device took it. Nothing was changed.";
        var (vm, machine) = Create();
        machine.InstallResult = o => new InstallResult(o, InstallStage.Skipped, 259, reason);
        await vm.ScanAsync();

        await InstallAndWait(vm);

        var row = Assert.Single(vm.Items.OfType<DriverRowViewModel>());
        Assert.Equal(reason, row.ResultDetail);
        Assert.Equal("Nothing changed", row.StatusText);
        Assert.Contains(vm.Legend, l => l.Text == "1 left unchanged");
        Assert.DoesNotContain(vm.Legend, l => l.Text.EndsWith("not started", StringComparison.Ordinal));
    }
}
