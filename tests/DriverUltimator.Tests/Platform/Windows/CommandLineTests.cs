using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Windows;

namespace DriverUltimator.Tests.Platform.Windows;

public class CommandLineTests
{
    [Theory]
    [InlineData("setup.exe /s", new[] { "setup.exe", "/s" })]
    [InlineData("HPUP.exe", new[] { "HPUP.exe" })]
    [InlineData("  \"Install.cmd\"  ", new[] { "Install.cmd" })]
    [InlineData("\"C:\\Program Files\\HP\\setup.exe\" -s -a \"/s /v/qn\"", new[] { @"C:\Program Files\HP\setup.exe", "-s", "-a", "/s /v/qn" })]
    [InlineData("cmd /c \"setup.exe /s\"", new[] { "cmd", "/c", "setup.exe /s" })]
    [InlineData("\"SetupME.exe\" -s -overwrite -report %temp%", new[] { "SetupME.exe", "-s", "-overwrite", "-report", "%temp%" })]
    [InlineData("n1cx30w.exe /VERYSILENT /DIR=C:\\pkg /EXTRACT=\"YES\"", new[] { "n1cx30w.exe", "/VERYSILENT", @"/DIR=C:\pkg", "/EXTRACT=YES" })]
    [InlineData("\"C:\\dir\\\" next", new[] { @"C:\dir\", "next" })]
    [InlineData("a.exe \"C:\\dir\\\\\" next", new[] { "a.exe", @"C:\dir\", "next" })]
    [InlineData("a.exe \\\"quoted\\\"", new[] { "a.exe", "\"quoted\"" })]
    [InlineData("a.exe \"say \"\"hi\"\"\"", new[] { "a.exe", "say \"hi\"" })]
    [InlineData("a.exe C:\\path\\with\\backslashes", new[] { "a.exe", @"C:\path\with\backslashes" })]
    [InlineData("a.exe \"\"", new[] { "a.exe", "" })]
    [InlineData("a.exe\t/x\r\n/y", new[] { "a.exe", "/x", "/y" })]
    public void Splits_like_windows(string commandLine, string[] expected) =>
        Assert.Equal(expected, CommandLine.Split(commandLine));

    [Fact]
    public void Splits_argument_strings_without_a_program()
    {
        Assert.Equal(["/s", "/v\"/qn\""], CommandLine.Split("/s /v\\\"/qn\\\"", firstIsProgram: false));
        Assert.Equal(["-s", "-noreboot"], CommandLine.Split("-s -noreboot", firstIsProgram: false));
        Assert.Empty(CommandLine.Split("   ", firstIsProgram: false));
        Assert.Empty(CommandLine.Split(null, firstIsProgram: false));
    }

    [Theory]
    [InlineData("simple")]
    [InlineData("with space")]
    [InlineData(@"C:\Program Files\App\")]
    [InlineData("say \"hi\"")]
    [InlineData(@"back\\slash\""quote")]
    [InlineData("")]
    [InlineData("--flag=a b")]
    public void Quote_round_trips_through_split(string argument)
    {
        var line = "app.exe " + CommandLine.Quote(argument);

        Assert.Equal(["app.exe", argument], CommandLine.Split(line));
    }

    [Fact]
    public void Join_only_quotes_what_needs_it() =>
        Assert.Equal("--scan \"C:\\My Files\\\\\" \"\"", CommandLine.Join(["--scan", @"C:\My Files\", ""]));
}

public class InstallCommandsTests
{
    [Fact]
    public void Lenovo_placeholders_are_replaced_case_insensitively()
    {
        var result = InstallCommands.ExpandLenovoPlaceholders("n1cx30w.exe /VERYSILENT /DIR=%PACKAGEPATH% /EXTRACT=\"YES\"", @"C:\work\package", @"C:\Windows");

        Assert.Equal(@"n1cx30w.exe /VERYSILENT /DIR=C:\work\package /EXTRACT=""YES""", result);
        Assert.Equal(@"C:\work\package\setup.exe -s", InstallCommands.ExpandLenovoPlaceholders(@"%packagepath%\setup.exe -s", @"C:\work\package\", @"C:\Windows"));
    }

    [Fact]
    public void Lenovo_placeholder_glued_to_a_file_name_gets_a_separator() =>
        Assert.Equal(@"C:\pkg\setup.exe /s", InstallCommands.ExpandLenovoPlaceholders("%PACKAGEPATH%setup.exe /s", @"C:\pkg", @"C:\Windows"));

    [Fact]
    public void Lenovo_extract_command_keeps_a_spaced_package_path_as_one_argument() =>
        Assert.Equal(
            ["n1cx30w.exe", "/VERYSILENT", @"/DIR=C:\Users\Jo Smith\pkg", "/EXTRACT=YES"],
            InstallCommands.SplitAndExpandLenovo("n1cx30w.exe /VERYSILENT /DIR=%PACKAGEPATH% /EXTRACT=\"YES\"", @"C:\Users\Jo Smith\pkg", @"C:\Windows"));

    [Theory]
    [InlineData(@"%PACKAGEPATH%\setup.exe -s", @"C:\Users\Jo Smith\pkg", @"""C:\Users\Jo Smith\pkg\setup.exe"" -s")]
    [InlineData(@"%PACKAGEPATH%\setup.exe -s", @"C:\Users\Jo\pkg", @"C:\Users\Jo\pkg\setup.exe -s")]
    [InlineData(@"""%PACKAGEPATH%\setup.exe"" -s", @"C:\Users\Jo Smith\pkg", @"""C:\Users\Jo Smith\pkg\setup.exe"" -s")]
    [InlineData(@"%PACKAGEPATH%\a.exe /log=%PACKAGEPATH%\a.log", @"C:\R&D\pkg", @"""C:\R&D\pkg\a.exe"" ""/log=C:\R&D\pkg\a.log""")]
    [InlineData(@"setup.exe  /s", @"C:\Users\Jo Smith\pkg", @"setup.exe  /s")]
    public void Lenovo_install_command_line_quotes_expanded_paths_for_cmd(string template, string packagePath, string expected) =>
        Assert.Equal(expected, InstallCommands.ExpandLenovoCommandLine(template, packagePath, @"C:\Windows"));

    [Fact]
    public void Lenovo_windows_placeholder_is_replaced() =>
        Assert.Equal(@"C:\Windows\System32\pnputil.exe /add-driver C:\pkg\x.inf", InstallCommands.ExpandLenovoPlaceholders(@"%WINDOWS%\System32\pnputil.exe /add-driver %PACKAGEPATH%\x.inf", @"C:\pkg", @"C:\Windows\"));

    [Fact]
    public void Program_is_resolved_in_the_package_folder_or_as_a_windows_tool()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Uses Windows paths.");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\x\setup.exe", @"C:\x\src\HPUP.exe", @"D:\abs.exe" };
        bool Exists(string p) => existing.Contains(p);

        Assert.Equal(@"C:\x\setup.exe", InstallCommands.ResolveProgram("setup.exe", @"C:\x", Exists));
        Assert.Equal(@"C:\x\src\HPUP.exe", InstallCommands.ResolveProgram(@"src\HPUP.exe", @"C:\x", Exists));
        Assert.Equal(@"D:\abs.exe", InstallCommands.ResolveProgram(@"D:\abs.exe", @"C:\x", Exists));
        Assert.Equal("cmd", InstallCommands.ResolveProgram("cmd", @"C:\x", Exists));
        Assert.Equal("msiexec.exe", InstallCommands.ResolveProgram("msiexec.exe", @"C:\x", Exists));
        Assert.Null(InstallCommands.ResolveProgram("missing.exe", @"C:\x", Exists));
        Assert.Null(InstallCommands.ResolveProgram(@"..\..\Windows\evil.exe", @"C:\x", Exists));
    }

    [Fact]
    public void Arguments_for_each_vendor()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Uses Windows paths.");
        Assert.Equal(["-e", "-s", "-f", @"C:\w x\softpaq"], InstallCommands.HpExtractArguments(@"C:\w x\softpaq"));
        Assert.Equal(["/s", @"/l=C:\work\dell.log"], InstallCommands.DellArguments(@"C:\work"));
        Assert.Equal(["-s", "-noreboot", "-noeula"], InstallCommands.NvidiaArguments(null));
        Assert.Equal(["-s", "-n"], InstallCommands.NvidiaArguments("-s -n"));
        Assert.Equal([@"C:\d\a.cab", "-F:*", @"C:\d\drivers"], InstallCommands.ExpandArguments(@"C:\d\a.cab", @"C:\d\drivers"));
        Assert.Equal(["/add-driver", @"C:\d\drivers\*.inf", "/subdirs", "/install"], InstallCommands.PnpUtilArguments(@"C:\d\drivers"));
    }

    [Fact]
    public void Batch_script_runs_the_command_verbatim_from_the_folder_and_returns_its_exit_code()
    {
        var script = InstallCommands.BatchScript("\"C:\\a b\\setup.exe\" -s", @"C:\a b");

        Assert.Contains("cd /d \"C:\\a b\"\r\n", script, StringComparison.Ordinal);
        Assert.Contains("call \"C:\\a b\\setup.exe\" -s\r\n", script, StringComparison.Ordinal);
        Assert.EndsWith("exit /b %ERRORLEVEL%\r\n", script, StringComparison.Ordinal);
    }
}

public class InstallExitCodesTests
{
    [Theory]
    [InlineData(0, true, true)]
    [InlineData(1168, true, true)] // Real HP SoftPaqs return 1168 after a successful extract-only run.
    [InlineData(1168, false, false)]
    [InlineData(0, false, false)]
    [InlineData(2, true, false)]
    public void Hp_extract_success_needs_files_and_a_known_exit_code(int exit, bool files, bool expected)
    {
        Assert.Equal(expected, InstallExitCodes.IsHpExtractSuccess(exit, files));
    }

    [Theory]
    [InlineData(0, InstallStage.Succeeded)]
    [InlineData(3010, InstallStage.SucceededRebootRequired)]
    [InlineData(1, InstallStage.Failed)]
    [InlineData(1603, InstallStage.Failed)]
    public void Default_codes(int exit, InstallStage expected) =>
        Assert.Equal(expected, InstallExitCodes.Map(exit, [0], [3010]));

    [Fact]
    public void Catalog_codes_are_honoured_and_reboot_wins()
    {
        Assert.Equal(InstallStage.Succeeded, InstallExitCodes.Map(1, [0, 1], [3010]));
        Assert.Equal(InstallStage.SucceededRebootRequired, InstallExitCodes.Map(1, [0, 1], [1]));
        Assert.Equal(InstallStage.Succeeded, InstallExitCodes.Map(0, [], []));
    }

    [Theory]
    [InlineData(0, InstallStage.Succeeded)]
    [InlineData(2, InstallStage.SucceededRebootRequired)]
    [InlineData(1, InstallStage.Failed)]
    [InlineData(3, InstallStage.Failed)]
    [InlineData(5, InstallStage.Failed)]
    public void Dell_codes(int exit, InstallStage expected) =>
        Assert.Equal(expected, InstallExitCodes.MapDell(exit, new InstallSpec { Method = InstallMethod.DellUpdatePackage }));

    [Theory]
    [InlineData(0, InstallStage.Succeeded)]
    [InlineData(3010, InstallStage.SucceededRebootRequired)]
    [InlineData(1641, InstallStage.SucceededRebootRequired)]
    [InlineData(259, InstallStage.Skipped)]
    [InlineData(2, InstallStage.Failed)]
    public void PnpUtil_codes(int exit, InstallStage expected) =>
        Assert.Equal(expected, InstallExitCodes.MapPnpUtil(exit));

    [Fact]
    public void Messages_are_friendly()
    {
        Assert.Equal("Installed. Restart your PC to finish.", InstallExitCodes.Message(InstallStage.SucceededRebootRequired, 3010, InstallMethod.SilentExe));
        Assert.Contains("already installed or is older", InstallExitCodes.Message(InstallStage.Failed, 3, InstallMethod.DellUpdatePackage), StringComparison.Ordinal);
        Assert.Contains("administrator", InstallExitCodes.Message(InstallStage.Failed, 740, InstallMethod.SilentExe), StringComparison.Ordinal);
        Assert.Contains("(exit code 42) See the log.", InstallExitCodes.Message(InstallStage.Failed, 42, InstallMethod.SilentExe, "See the log."), StringComparison.Ordinal);
        Assert.Contains("no device took it", InstallExitCodes.Message(InstallStage.Skipped, 259, InstallMethod.InfCab), StringComparison.Ordinal);
    }
}
