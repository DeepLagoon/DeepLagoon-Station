using System.IO;
using System.Linq;
using YamlDotNet.RepresentationModel;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingStore
{
    /// <summary>Account/identity proof comes from the sole saved grid root, never a passenger's deed.</summary>
    public static (Guid Owner, Guid Identity) ReadStoredOwnership(StoredShuttle ship)
    {
        if (ship.Checksum != Hash(ship.Grid)) return default;
        var stream = new YamlStream();
        stream.Load(new StringReader(ship.Grid));
        if (stream.Documents.Single().RootNode is not YamlMappingNode root ||
            !root.Children.TryGetValue("grids", out var grids) || grids is not YamlSequenceNode { Children.Count: 1 } gridIds ||
            !root.Children.TryGetValue("entities", out var groupsNode) || groupsNode is not YamlSequenceNode groups)
            return default;
        var grid = gridIds.Children[0].ToString();
        foreach (var group in groups.Children.OfType<YamlMappingNode>())
        {
            if (!group.Children.TryGetValue("entities", out var list) || list is not YamlSequenceNode entities) continue;
            foreach (var entity in entities.Children.OfType<YamlMappingNode>())
            {
                if (Value(entity, "uid") != grid || !entity.Children.TryGetValue("components", out var nodes) || nodes is not YamlSequenceNode components) continue;
                var parking = components.Children.OfType<YamlMappingNode>().SingleOrDefault(component => Value(component, "type") == "ParkingShuttle");
                if (parking != null && Guid.TryParse(Value(parking, "owner"), out var owner) &&
                    Guid.TryParse(Value(parking, "identity"), out var identity)) return (owner, identity);
                return default;
            }
        }
        return default;
    }
}
