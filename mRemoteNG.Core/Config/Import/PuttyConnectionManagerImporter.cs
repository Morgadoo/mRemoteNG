using mRemoteNG.Core.Config.Serializers.Misc;
using mRemoteNG.Core.Container;

namespace mRemoteNG.Core.Config.Import
{
    /// <summary>Imports a PuTTY Connection Manager database (.dat); each database in it becomes a folder.</summary>
    public sealed class PuttyConnectionManagerImporter : IConnectionImporter
    {
        public ImportResult Import(string source, ContainerInfo destinationContainer)
        {
            ArgumentNullException.ThrowIfNull(destinationContainer);
            var xml = ImportHelpers.ReadFile(source);
            var deserializer = new PuttyConnectionManagerDeserializer();
            var model = deserializer.Deserialize(xml);
            return ImportHelpers.AddNodes(model.RootNode.Children, destinationContainer, deserializer.Warnings);
        }
    }
}
