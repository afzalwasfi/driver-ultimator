using DriverUltimator.App.ViewModels;
using DriverUltimator.Core.Models;

namespace DriverUltimator.Tests.App;

public class DriverRowViewModelTests
{
    private static DeviceReport Report(DriverOffer offer) => new()
    {
        Device = AppTest.Device("me", "Intel Management Engine Interface"),
        Status = DriverStatus.UpdateAvailable,
        BestOffer = offer,
    };

    [Theory]
    [InlineData("Intel Management Engine Firmware")]
    [InlineData("ThinkPad BIOS Update")]
    [InlineData("UEFI Capsule Update")]
    [InlineData("Intel Thunderbolt NVM Update")]
    [InlineData("ThinkPad Embedded Controller Update")]
    [InlineData("ThinkPad USB-C Dock Firmware")]
    public void Firmware_filed_as_a_driver_is_not_selected(string title)
    {
        var offer = AppTest.Offer(title, "me");

        Assert.False(new DriverRowViewModel(Report(offer), null).IsSelected);
        Assert.False(new DriverRowViewModel(offer, null).IsSelected);
    }

    [Theory]
    [InlineData("Intel Management Engine Interface Driver")]
    [InlineData("Intel WLAN Driver")]
    [InlineData("Realtek Card Reader Driver")]
    public void Drivers_are_selected(string title)
    {
        var offer = AppTest.Offer(title, "me");

        Assert.True(new DriverRowViewModel(Report(offer), null).IsSelected);
        Assert.True(new DriverRowViewModel(offer, null).IsSelected);
    }

    [Fact]
    public void A_driver_skipped_after_a_stop_before_it_ran_says_it_was_not_started()
    {
        var offer = AppTest.Offer("Intel WLAN Driver", "me");
        var row = new DriverRowViewModel(Report(offer), null);
        row.BeginInstall();

        row.Apply(new InstallProgress(offer, InstallStage.Skipped, Message: "Not installed: stopped before this driver."), stopRequested: true);

        Assert.True(row.IsNotStarted);
        Assert.Equal("Not started", row.StatusText);
        Assert.Equal("Not installed: stopped before this driver.", row.ResultDetail);
        Assert.False(row.Succeeded);
    }

    [Fact]
    public void A_driver_skipped_without_a_message_after_a_stop_still_says_why()
    {
        var offer = AppTest.Offer("Intel WLAN Driver", "me");
        var row = new DriverRowViewModel(Report(offer), null);
        row.BeginInstall();

        row.Apply(new InstallProgress(offer, InstallStage.Skipped), stopRequested: true);

        Assert.True(row.IsNotStarted);
        Assert.False(string.IsNullOrWhiteSpace(row.ResultDetail));
    }

    [Fact]
    public void A_driver_that_ran_and_changed_nothing_keeps_the_installer_reason()
    {
        var offer = AppTest.Offer("Intel WLAN Driver", "me");
        var row = new DriverRowViewModel(Report(offer), null);
        row.BeginInstall();
        row.Apply(new InstallProgress(offer, InstallStage.Installing), stopRequested: true);

        row.Apply(new InstallProgress(offer, InstallStage.Skipped, 1, "No device took the driver."), stopRequested: true);

        Assert.False(row.IsNotStarted);
        Assert.Equal("Nothing changed", row.StatusText);
        Assert.Equal("No device took the driver.", row.ResultDetail);
    }

    [Fact]
    public void A_shared_package_that_changed_nothing_is_not_mistaken_for_not_started()
    {
        var offer = AppTest.Offer("Intel Chipset Utility", "me");
        var row = new DriverRowViewModel(Report(offer), null);
        row.BeginInstall();

        // The second device a package covers gets the result straight from the queue.
        row.Apply(new InstallProgress(offer, InstallStage.Skipped, 1, "No device took the driver."));

        Assert.False(row.IsNotStarted);
        Assert.Equal("Nothing changed", row.StatusText);
    }

    [Fact]
    public void A_row_left_waiting_when_installing_stops_is_not_started()
    {
        var offer = AppTest.Offer("Intel WLAN Driver", "me");
        var row = new DriverRowViewModel(Report(offer), null);
        row.BeginInstall();

        row.MarkNotStarted();

        Assert.True(row.IsNotStarted);
        Assert.Equal("Not started", row.StatusText);
        Assert.StartsWith("Not installed:", row.ResultDetail, StringComparison.Ordinal);
    }
}
