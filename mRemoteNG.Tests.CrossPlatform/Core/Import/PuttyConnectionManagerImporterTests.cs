using FluentAssertions;
using mRemoteNG.Core.Config.Import;
using mRemoteNG.Core.Config.Serializers.Misc;
using mRemoteNG.Core.Connection.Protocol;
using mRemoteNG.Core.Container;
using mRemoteNG.Core.Security.Factories;
using Xunit;
using static mRemoteNG.Tests.CrossPlatform.Core.Import.ImportTestHelpers;

namespace mRemoteNG.Tests.CrossPlatform.Core.Import;

/// <summary>Uses the legacy PuTTY Connection Manager fixture and expectations from mRemoteNGTests.</summary>
public class PuttyConnectionManagerImporterTests
{
    [Fact]
    public void Import_ReadsFoldersAndConnections()
    {
        var root = NewRoot();

        new ConnectionImportService(new CryptoProviderFactory())
            .Import(ImportSourceType.PuttyConnectionManager, Fixture("test_puttyConnectionManager_database.dat"), root);

        var database = Folder(root.Children, "test_puttyConnectionManager_database");
        Folder(database.Children, "TelnetFolder").Children.Should().BeEmpty();
        var ssh = Connection(Folder(database.Children, "SSHFolder").Children, "my ssh connection");
        ssh.Protocol.Should().Be(ProtocolType.SSH2);
        ssh.Hostname.Should().Be("server1.mydomain.com");
        ssh.Port.Should().Be(22);
        ssh.Username.Should().Be("mysshusername");
        ssh.Password.Should().Be("password123");
        ssh.Description.Should().Be("My Description Here");
        ssh.PuttySession.Should().Be("MyCustomPuttySession");
    }

    [Fact]
    public void Deserialize_SkipsUnknownProtocols_AndDefaultsABadPort()
    {
        var deserializer = new PuttyConnectionManagerDeserializer();

        var model = deserializer.Deserialize("""
            <configuration><root type="database" name="db">
              <connection type="PuTTY" name="odd"><connection_info><protocol>Serial</protocol></connection_info></connection>
              <connection type="PuTTY" name="sw"><connection_info><protocol>Telnet</protocol><host>sw1</host><port/></connection_info></connection>
            </root></configuration>
            """);

        var only = model.RootNode.Children.OfType<ContainerInfo>().Single().Children.Should().ContainSingle().Subject;
        (only.Name, only.Protocol, only.Port).Should().Be(("sw", ProtocolType.Telnet, 23));
        deserializer.Warnings.Should().ContainSingle().Which.Should().Contain("odd");
    }

    [Fact]
    public void Deserialize_AnotherXmlFile_IsRejected() =>
        new PuttyConnectionManagerDeserializer().Invoking(d => d.Deserialize("<configuration/>"))
            .Should().Throw<InvalidDataException>();
}

public class ImportSourceDetectorTests
{
    [Theory]
    [InlineData("confCons_v2_6.xml", ImportSourceType.MRemoteNGXml)]
    [InlineData("confCons_v2_6_fullencryption.xml", ImportSourceType.MRemoteNGXml)]
    [InlineData("test_securecrt.xml", ImportSourceType.SecureCrt)]
    [InlineData("test_rdcman_v2_7_schema3.rdg", ImportSourceType.RemoteDesktopConnectionManager)]
    [InlineData("test_remotedesktopconnection.rdp", ImportSourceType.RemoteDesktopConnectionFile)]
    [InlineData("test_puttyConnectionManager_database.dat", ImportSourceType.PuttyConnectionManager)]
    [InlineData("Import/legacy_mremoteng_export.csv", ImportSourceType.MRemoteNGCsv)]
    [InlineData("Import/rdm_export.csv", ImportSourceType.RemoteDesktopManager)]
    [InlineData("Import/ssh/config", ImportSourceType.OpenSshConfig)]
    [InlineData("no-such-file.xml", null)]
    public void Detect_TellsTheKindFromTheContent(string file, ImportSourceType? expected) =>
        ImportSourceDetector.Detect(Fixture(file.Split('/'))).Should().Be(expected);
}
