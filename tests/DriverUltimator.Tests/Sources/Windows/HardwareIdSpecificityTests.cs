using System.Xml.Linq;
using DriverUltimator.Core.Sources.Windows;

namespace DriverUltimator.Tests.Sources.Windows;

/// <summary>Windows ranks a SUBSYS+REV match above a SUBSYS match, which ranks above a plain VEN&amp;DEV match.</summary>
public class HardwareIdSpecificityTests
{
    private const string Gpu = @"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_07";

    private static ParsedDevice Dev(params string[] ids) => new(TestSystems.Device("d", ids));

    private static readonly ParsedDevice UhdGraphics = Dev(
        Gpu,
        @"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C",
        @"PCI\VEN_8086&DEV_5917&CC_030000",
        @"PCI\VEN_8086&DEV_5917&CC_0300");

    [Theory]
    [InlineData(Gpu, nameof(MatchStrength.ExactRevision))]
    [InlineData(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C", nameof(MatchStrength.ExactSubsystem))]
    [InlineData(@"PCI\VEN_8086&DEV_5917&SUBSYS_83B2103C&REV_02", nameof(MatchStrength.ExactSubsystem))]
    [InlineData(@"PCI\VEN_8086&DEV_5917", nameof(MatchStrength.SameChip))]
    [InlineData(@"PCI\VEN_8086&DEV_5917&SUBSYS_824B103C&REV_07", nameof(MatchStrength.SameChip))]
    public void Strength_follows_the_specificity_of_the_catalog_id(string catalogId, string expected) =>
        Assert.Equal(Enum.Parse<MatchStrength>(expected), HardwareIdMatcher.Match(catalogId, UhdGraphics));

    [Fact]
    public void Strengths_are_ordered_from_least_to_most_specific()
    {
        Assert.True(MatchStrength.Prefix < MatchStrength.SameChip);
        Assert.True(MatchStrength.SameChip < MatchStrength.ExactSubsystem);
        Assert.True(MatchStrength.ExactSubsystem < MatchStrength.ExactRevision);
    }

    [Fact]
    public void A_line_for_the_exact_revision_outranks_a_subsys_only_line()
    {
        // Two catalog lines name this board: one for its exact chip revision, one for any revision.
        // Windows binds the driver listed for the exact revision, so only that SoftPaq is offered;
        // the other would be installed and never used, and offered again after every install.
        var catalog = HpReferenceCatalog.Parse(XDocument.Parse(
            """
            <ImagePal>
              <Devices>
                <Device><DeviceId>PCI\VEN_8086&amp;DEV_5917&amp;SUBSYS_83B2103C&amp;REV_07</DeviceId><DriverVersion>31.0.101.2130</DriverVersion><Solutions><UpdateInfo IdRef="sp1" /></Solutions></Device>
                <Device><DeviceId>PCI\VEN_8086&amp;DEV_5917&amp;SUBSYS_83B2103C</DeviceId><DriverVersion>31.0.101.2200</DriverVersion><Solutions><UpdateInfo IdRef="sp2" /></Solutions></Device>
              </Devices>
              <Solutions>
                <UpdateInfo><Id>sp1</Id><Name>Revision 07 driver</Name><Category>Driver - Graphics</Category><Version>1.0</Version><Url>ftp.hp.com/pub/softpaq/sp1.exe</Url></UpdateInfo>
                <UpdateInfo><Id>sp2</Id><Name>Any revision driver</Name><Category>Driver - Graphics</Category><Version>1.0</Version><Url>ftp.hp.com/pub/softpaq/sp2.exe</Url></UpdateInfo>
              </Solutions>
            </ImagePal>
            """));

        var offers = catalog.BuildOffers([UhdGraphics.Device], "hp", "HP");

        Assert.Equal("Revision 07 driver", Assert.Single(offers).Title);
    }
}
