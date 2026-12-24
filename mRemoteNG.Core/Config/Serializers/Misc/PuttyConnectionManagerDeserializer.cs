using System.Globalization;
using System.Xml;
using mRemoteNG.Core.Connection;
using mRemoteNG.Core.Connection.Protocol;
using mRemoteNG.Core.Container;
using mRemoteNG.Core.Tree;
using mRemoteNG.Core.Tree.Root;

namespace mRemoteNG.Core.Config.Serializers.Misc
{
    /// <summary>
    /// Reads a PuTTY Connection Manager database (.dat, an XML document). Its databases and folders become
    /// folders, its connections SSH or Telnet connections with their login and password.
    /// </summary>
    /// <remarks>
    /// Differences from the legacy importer: a connection that cannot be used (another protocol) is skipped
    /// with a warning instead of aborting the import, and a missing or invalid port becomes the default one.
    /// </remarks>
    public class PuttyConnectionManagerDeserializer : IDeserializer<string, ConnectionTreeModel>
    {
        private readonly List<string> _warnings = [];

        public IReadOnlyList<string> Warnings => _warnings;

        /// <exception cref="InvalidDataException">The document is not a PuTTY Connection Manager database.</exception>
        public ConnectionTreeModel Deserialize(string content)
        {
            _warnings.Clear();
            var root = new RootNodeInfo(RootNodeType.Connection);
            var databases = SecureXml.Load(content).SelectNodes("/configuration/root[@type='database']");
            if (databases is null || databases.Count == 0)
                throw new InvalidDataException("Not a PuTTY Connection Manager database: no database element found.");

            foreach (var database in databases.OfType<XmlElement>())
                ImportFolder(database, root);
            return new ConnectionTreeModel(root);
        }

        private void ImportFolder(XmlElement element, ContainerInfo parent)
        {
            var folder = ImportNodeFactory.NewContainer(element.GetAttribute("name"));
            folder.IsExpanded = !bool.TryParse(element.GetAttribute("expanded"), out var expanded) || expanded;
            parent.AddChild(folder);

            foreach (var child in element.ChildNodes.OfType<XmlElement>())
            {
                if (child.Name == "container")
                    ImportFolder(child, folder);
                else if (child.Name == "connection" && ReadConnection(child) is { } connection)
                    folder.AddChild(connection);
            }
        }

        private ConnectionInfo? ReadConnection(XmlElement element)
        {
            var name = Text(element, "connection_info/name") is { Length: > 0 } text ? text : element.GetAttribute("name");
            var protocolName = Text(element, "connection_info/protocol");
            ProtocolType? protocol = protocolName.ToLowerInvariant() switch
            {
                "ssh" => ProtocolType.SSH2,
                "telnet" => ProtocolType.Telnet,
                "rlogin" => ProtocolType.Rlogin,
                "raw" => ProtocolType.RAW,
                _ => null,
            };
            if (protocol is null)
            {
                _warnings.Add($"Connection \"{name}\" skipped: unsupported protocol \"{protocolName}\".");
                return null;
            }

            var connection = ImportNodeFactory.NewConnection(protocol.Value);
            connection.Name = name;
            connection.Hostname = Text(element, "connection_info/host");
            connection.Description = Text(element, "connection_info/description");
            connection.Username = Text(element, "login/login");
            connection.Password = Text(element, "login/password");
            if (int.TryParse(Text(element, "connection_info/port"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)
                && port is > 0 and <= 65535)
                connection.Port = port;
            if (Text(element, "connection_info/session") is { Length: > 0 } session)
                connection.PuttySession = session;
            return connection;
        }

        private static string Text(XmlElement element, string path) =>
            element.SelectSingleNode(path)?.InnerText.Trim() ?? string.Empty;
    }
}
