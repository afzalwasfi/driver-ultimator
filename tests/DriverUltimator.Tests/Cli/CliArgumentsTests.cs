using DriverUltimator.Cli;

namespace DriverUltimator.Tests.Cli;

public class CliArgumentsTests
{
    [Fact]
    public void Scan_with_json_parses()
    {
        var (args, error) = CliArguments.Parse(["scan", "--json"]);

        Assert.Null(error);
        Assert.Equal(CliCommand.Scan, args!.Command);
        Assert.True(args.Json);
    }

    [Fact]
    public void The_words_after_find_become_one_query()
    {
        var (args, error) = CliArguments.Parse(["find", "EliteBook", "840", "G5", "--json"]);

        Assert.Null(error);
        Assert.Equal("EliteBook 840 G5", args!.Query);
        Assert.True(args.Json);
    }

    [Fact]
    public void A_quoted_hardware_id_keeps_its_backslash_and_ampersand()
    {
        var (args, _) = CliArguments.Parse(["find", @"PCI\VEN_8086&DEV_9D71"]);

        Assert.Equal(@"PCI\VEN_8086&DEV_9D71", args!.Query);
    }

    [Theory]
    [InlineData("--to", "C:\\Drivers")]
    [InlineData("--to=C:\\Drivers", null)]
    public void Download_takes_the_folder_in_either_form(string first, string? second)
    {
        string[] argv = second is null ? ["download", "83B2", first, "--include-firmware"] : ["download", "83B2", first, second, "--include-firmware"];

        var (args, error) = CliArguments.Parse(argv);

        Assert.Null(error);
        Assert.Equal(CliCommand.Download, args!.Command);
        Assert.Equal("83B2", args.Query);
        Assert.Equal("C:\\Drivers", args.To);
        Assert.True(args.IncludeFirmware);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("/?")]
    public void Help_wins_wherever_it_appears(string flag)
    {
        var (args, error) = CliArguments.Parse(["download", flag]);

        Assert.Null(error);
        Assert.Equal(CliCommand.Help, args!.Command);
    }

    [Fact]
    public void Version_parses()
    {
        Assert.Equal(CliCommand.Version, CliArguments.Parse(["--version"]).Arguments!.Command);
    }

    [Theory]
    [InlineData(new string[0], "No command")]
    [InlineData(new[] { "update" }, "Unknown command 'update'")]
    [InlineData(new[] { "install" }, "no install command")]
    [InlineData(new[] { "scan", "--verbose" }, "Unknown option '--verbose'")]
    [InlineData(new[] { "scan", "hp" }, "scan takes no search text")]
    [InlineData(new[] { "find" }, "find needs")]
    [InlineData(new[] { "download", "83B2" }, "--to <folder>")]
    [InlineData(new[] { "download", "83B2", "--to" }, "--to needs a folder")]
    [InlineData(new[] { "download", "83B2", "--to", "x", "--json" }, "--json works with scan and find")]
    [InlineData(new[] { "scan", "--include-firmware" }, "download only")]
    [InlineData(new[] { "find", "x", "--to", "y" }, "download only")]
    public void Bad_command_lines_come_back_as_an_error(string[] argv, string expected)
    {
        var (_, error) = CliArguments.Parse(argv);

        Assert.NotNull(error);
        Assert.Contains(expected, error, StringComparison.OrdinalIgnoreCase);
    }
}
