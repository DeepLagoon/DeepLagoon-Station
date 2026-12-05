using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Content.Server.Shuttles.Components;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.Server._DeepLagoon.ShuttleParking;

/// <summary>Builds a disposable hull and docking-port file without deserializing saved equipment.</summary>
internal static class ParkingPreviewGeometry
{
    internal sealed record DockDefaults(bool Anchored, DockType Type, bool ReceiveOnly, Vector2 Position, Angle Rotation);

    // Capture prototype values on the simulation thread. The YAML worker only reads this owned catalog.
    internal static Dictionary<string, DockDefaults> CaptureDocks(IPrototypeManager prototypes)
    {
        var result = new Dictionary<string, DockDefaults>();
        foreach (var prototype in prototypes.EnumeratePrototypes<EntityPrototype>())
        {
            if (!prototype.Components.TryGetValue("Docking", out var entry) || entry.Component is not DockingComponent dock)
                continue;
            var transform = prototype.Components.TryGetValue("Transform", out var transformEntry)
                ? transformEntry.Component as TransformComponent : null;
            result.Add(prototype.ID, new(transform?.Anchored ?? false, dock.DockType, dock.ReceiveOnly,
                transform?.LocalPosition ?? Vector2.Zero, transform?.LocalRotation ?? Angle.Zero));
        }
        return result;
    }

    internal static string Build(string yaml, Guid identity, Guid owner, IReadOnlyDictionary<string, DockDefaults> catalog)
    {
        var root = (MappingDataNode)DataNodeParser.ParseYamlStream(new StringReader(yaml)).Single().Root;
        var gridIds = root.Get<SequenceDataNode>("grids");
        if (gridIds.Count != 1)
            throw new InvalidDataException("Сохранение должно содержать один корпус шаттла.");
        var gridId = ((ValueDataNode)gridIds[0]).Value;
        var entities = root.Get<SequenceDataNode>("entities").Cast<MappingDataNode>()
            .SelectMany(group => group.Get<SequenceDataNode>("entities").Cast<MappingDataNode>()
                .Select(entity => (Prototype: Value(group, "proto") ?? "", Entity: entity))).ToArray();
        var original = entities.Single(entity => Value(entity.Entity, "uid") == gridId);
        var grid = FindComponent(original.Entity, "MapGrid");
        if (grid == null)
            throw new InvalidDataException("В сохранении отсутствует корпус шаттла.");
        var metadata = FindComponent(original.Entity, "ParkingShuttle");
        if (metadata == null ||
            !Guid.TryParse(Value(metadata, "identity"), out var savedIdentity) || savedIdentity != identity ||
            !Guid.TryParse(Value(metadata, "owner"), out var savedOwner) || savedOwner != owner)
            throw new InvalidDataException("Метаданные снимка не совпадают с сохранением.");

        // Empty prototypes prevent inherited machinery, containers, atmosphere, scripts and MapInit callbacks.
        var hull = grid.Copy();
        hull["canSplit"] = new ValueDataNode("false");
        var transform = Component("Transform");
        transform.Add("parent", new ValueDataNode("invalid"));
        var ship = Component("ParkingShuttle");
        ship.Add("identity", new ValueDataNode(identity.ToString()));
        ship.Add("owner", new ValueDataNode(owner.ToString()));
        var selected = new SequenceDataNode();
        selected.Add(Entity(gridId, new SequenceDataNode(Component("MetaData"), transform, hull,
            Component("Broadphase"), Component("Physics"), Component("Fixtures"), Component("Shuttle"), ship)));

        foreach (var (prototype, entity) in entities)
        {
            if (Value(entity, "uid") == gridId)
                continue;
            if (entity.TryGet<SequenceDataNode>("missingComponents", out var missing) &&
                missing.OfType<ValueDataNode>().Any(value => value.Value == "Docking"))
                continue;
            catalog.TryGetValue(prototype, out var defaults);
            var savedDock = FindComponent(entity, "Docking");
            if (defaults == null && savedDock == null)
                continue;
            var savedTransform = FindComponent(entity, "Transform");
            if (!bool.TryParse(Value(savedTransform, "anchored") ?? (defaults?.Anchored == true ? "true" : "false"), out var anchored) || !anchored)
                continue;
            if (Value(savedTransform, "parent") != gridId)
                throw new InvalidDataException("Закреплённый стыковочный порт должен принадлежать корпусу шаттла.");

            var dockTransform = Component("Transform");
            dockTransform.Add("parent", new ValueDataNode(gridId));
            dockTransform.Add("anchored", new ValueDataNode("true"));
            var position = defaults?.Position ?? Vector2.Zero;
            dockTransform.Add("pos", new ValueDataNode(Value(savedTransform, "pos") ??
                string.Create(CultureInfo.InvariantCulture, $"{position.X},{position.Y}")));
            dockTransform.Add("rot", new ValueDataNode(Value(savedTransform, "rot") ??
                string.Create(CultureInfo.InvariantCulture, $"{(defaults?.Rotation ?? Angle.Zero).Theta} rad")));
            var dock = Component("Docking");
            dock.Add("dockType", new ValueDataNode(Value(savedDock, "dockType") ?? (defaults?.Type ?? DockType.Airlock).ToString()));
            dock.Add("receiveOnly", new ValueDataNode(Value(savedDock, "receiveOnly") ?? (defaults?.ReceiveOnly == true ? "true" : "false")));
            selected.Add(Entity(Value(entity, "uid")!, new SequenceDataNode(Component("MetaData"), dockTransform, dock)));
        }

        if (selected.Count == 1)
            throw new InvalidDataException("У сохранённого шаттла нет закреплённых стыковочных портов.");
        var header = root.Get<MappingDataNode>("meta").Copy();
        header["entityCount"] = new ValueDataNode(selected.Count.ToString(CultureInfo.InvariantCulture));
        return new MappingDataNode
        {
            { "meta", header }, { "maps", new SequenceDataNode() }, { "grids", gridIds.Copy() },
            { "orphans", new SequenceDataNode(gridId) }, { "nullspace", new SequenceDataNode() },
            { "tilemap", root["tilemap"].Copy() },
            { "entities", new SequenceDataNode(new MappingDataNode
                { { "proto", new ValueDataNode("") }, { "entities", selected } }) },
        }.ToString();
    }

    private static MappingDataNode Component(string type) => new() { { "type", new ValueDataNode(type) } };

    private static MappingDataNode Entity(string id, SequenceDataNode components) => new()
    {
        { "uid", new ValueDataNode(id) }, { "mapInit", new ValueDataNode("true") },
        { "paused", new ValueDataNode("true") }, { "components", components },
    };

    private static string? Value(MappingDataNode? node, string key) =>
        node != null && node.TryGet<ValueDataNode>(key, out var value) ? value.Value : null;

    private static MappingDataNode? FindComponent(MappingDataNode entity, string type) =>
        entity.TryGet<SequenceDataNode>("components", out var values)
            ? values.OfType<MappingDataNode>().FirstOrDefault(component => Value(component, "type") == type) : null;
}
