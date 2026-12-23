using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Linux;
using DriverUltimator.Core.Sources.Linux;
using DriverUltimator.Tests.Platform.Linux;

namespace DriverUltimator.Tests.Sources.Linux;

public class FwupdSourceTests
{
    private const string Command = "fwupdmgr get-updates --json --no-unreported-check --no-metadata-check";

    private static FwupdSource Source(FakeProcessRunner runner, bool installed = true)
    {
        var fs = new FakeFileSystem();
        if (installed)
        {
            fs.Tool("/usr/bin/fwupdmgr");
        }

        return new FwupdSource(runner, new ListLog(), new ToolLocator(fs, "/usr/bin:/bin"));
    }

    [Fact]
    public async Task Each_device_with_a_release_becomes_a_standalone_firmware_offer()
    {
        var runner = new FakeProcessRunner().On(Command, Fixture.Read("linux", "fwupd-get-updates.json"));

        var offers = await Source(runner).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken);

        Assert.Equal(2, offers.Count);
        var dbx = offers[0];
        Assert.Equal("fwupd", dbx.SourceId);
        Assert.Equal("Device firmware (LVFS)", dbx.SourceName);
        Assert.Equal("UEFI:Linux Foundation UEFI dbx", dbx.Title);
        Assert.Equal("20230501", dbx.Version);
        Assert.Equal(new DateOnly(2023, 5, 1), dbx.ReleaseDate);
        Assert.True(dbx.IsFirmware);
        Assert.True(dbx.NewerThanInstalled);
        Assert.Equal("Firmware", dbx.Category);
        Assert.Null(dbx.DeviceInstanceId);
        Assert.Null(dbx.Download);
        Assert.Equal(InstallMethod.LinuxCommand, dbx.Install.Method);
        Assert.Equal(["fwupdmgr", "update", "-y", "--no-reboot-check", "362301da643102b9f38477387e2193e57abaa590"], dbx.Install.Command);
        Assert.Contains("Installed version: 371.", dbx.Description, StringComparison.Ordinal);
        Assert.Contains("- Requires a restart & Secure Boot", dbx.Description, StringComparison.Ordinal);
        Assert.Equal(new Uri("https://uefi.org/revocationlistfile"), dbx.DetailsUrl);

        var receiver = offers[1];
        Assert.Equal("Logitech, Inc. Unifying Receiver", receiver.Title);
        Assert.Equal("RQR12.11_B0032", receiver.Version);
    }

    [Fact]
    public async Task Exit_code_2_means_no_updates()
    {
        var runner = new FakeProcessRunner().On(Command, string.Empty, exitCode: 2, stderr: "No updatable devices");

        Assert.Empty(await Source(runner).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Nothing_to_do_error_after_plain_text_means_no_updates()
    {
        var runner = new FakeProcessRunner().On(Command, Fixture.Read("linux", "fwupd-no-updates.txt"), exitCode: 1);

        Assert.Empty(await Source(runner).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Text_saying_no_updates_available_is_empty()
    {
        Assert.Empty(FwupdParser.Parse("No updates available for remaining devices\n"));
        Assert.Empty(FwupdParser.Parse("{\"Devices\" : []}"));
    }

    [Fact]
    public async Task Other_fwupd_errors_are_reported_in_plain_english()
    {
        var runner = new FakeProcessRunner().On(Command, "{\"Error\":{\"Domain\":\"FwupdError\",\"Code\":4,\"Message\":\"Failed to connect to daemon\"}}", exitCode: 1);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Source(runner).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken));
        Assert.Equal("fwupd reported an error: Failed to connect to daemon", ex.Message);
    }

    [Fact]
    public async Task Cut_off_json_is_reported_as_a_fwupd_failure()
    {
        var json = Fixture.Read("linux", "fwupd-get-updates.json");
        var runner = new FakeProcessRunner().On(Command, json[..(json.Length / 2)], exitCode: 1, stderr: "Terminated");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Source(runner).FindOffersAsync(LinuxTestSystems.Ubuntu, [], null, TestContext.Current.CancellationToken));
        Assert.Equal("fwupdmgr failed with exit code 1: Terminated", ex.Message);
    }

    [Fact]
    public void Cut_off_json_with_exit_code_0_is_bad_data_not_a_parser_crash()
    {
        var ex = Assert.Throws<InvalidDataException>(() => FwupdParser.Parse("{\n  \"Devices\" : [\n    {\n      \"Name\" : \"UEFI dbx\","));

        Assert.StartsWith("fwupd returned JSON that could not be read", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Applies_only_on_linux_with_fwupdmgr()
    {
        Assert.True(Source(new FakeProcessRunner()).IsSupported(LinuxTestSystems.Ubuntu));
        Assert.False(Source(new FakeProcessRunner()).IsSupported(LinuxTestSystems.Windows));
        Assert.False(Source(new FakeProcessRunner(), installed: false).IsSupported(LinuxTestSystems.Ubuntu));
    }
}
