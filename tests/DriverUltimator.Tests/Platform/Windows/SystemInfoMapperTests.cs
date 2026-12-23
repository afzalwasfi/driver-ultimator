using System.Runtime.InteropServices;
using DriverUltimator.Core.Models;
using DriverUltimator.Core.Platform.Windows;

namespace DriverUltimator.Tests.Platform.Windows;

public class SystemInfoMapperTests
{
    [Fact]
    public void Maps_the_hp_elitebook_840_g5()
    {
        var facts = new WindowsSystemFacts(" HP ", "HP EliteBook 840 G5 ", "2FA64AV", "83B2", "Microsoft Windows 10 Pro", "10.0.19045", "19045", "22H2", "2009", Architecture.X64);

        var info = SystemInfoMapper.Map(facts);

        Assert.Equal(OsFamily.Windows, info.Os);
        Assert.Equal("Windows 10 Pro", info.OsName);
        Assert.Equal("10.0.19045", info.OsVersion);
        Assert.Equal(19045, info.WindowsBuild);
        Assert.Equal("22H2", info.WindowsDisplayVersion);
        Assert.Equal("x64", info.Architecture);
        Assert.Equal("HP", info.Manufacturer);
        Assert.Equal("HP EliteBook 840 G5", info.Model);
        Assert.Equal("2FA64AV", info.SystemSku);
        Assert.Equal("83B2", info.BaseboardProduct);
        Assert.Null(info.LenovoMachineType);
    }

    [Fact]
    public void Lenovo_machine_type_is_first_four_characters_of_model()
    {
        var facts = new WindowsSystemFacts("LENOVO", " 20QDCTO1WW", "LENOVO_MT_20QD_BU_Think_FM_ThinkPad X1 Carbon 7th", "20QDCTO1WW", "Microsoft Windows 11 Pro", "10.0.26100", "26100", "24H2", null, Architecture.X64);

        var info = SystemInfoMapper.Map(facts);

        Assert.Equal("20QD", info.LenovoMachineType);
        Assert.Equal("20QDCTO1WW", info.Model);
    }

    [Fact]
    public void Release_id_is_used_when_display_version_is_missing()
    {
        var facts = new WindowsSystemFacts("Dell Inc.", "Latitude 7490", "0816", " ", "Microsoft Windows 10 Enterprise", "10.0.18363", "18363", null, "1909", Architecture.X64);

        var info = SystemInfoMapper.Map(facts);

        Assert.Equal("1909", info.WindowsDisplayVersion);
        Assert.Null(info.BaseboardProduct);
    }

    [Theory]
    [InlineData(Architecture.X64, "x64")]
    [InlineData(Architecture.Arm64, "arm64")]
    [InlineData(Architecture.X86, "x86")]
    public void Architecture_names(Architecture arch, string expected) =>
        Assert.Equal(expected, SystemInfoMapper.ArchitectureName(arch));

    [Theory]
    [InlineData("To be filled by O.E.M.")]
    [InlineData("Default string")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Placeholders_become_null(string? value) => Assert.Null(SystemInfoMapper.Clean(value));
}
