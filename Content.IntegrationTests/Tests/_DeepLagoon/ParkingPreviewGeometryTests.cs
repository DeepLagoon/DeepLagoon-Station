using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class ParkingPreviewGeometryTests
{
    private static readonly Guid Identity = Guid.Parse("506e589b-bc5f-4583-a697-dd4507a0604a");
    private static readonly Guid Owner = Guid.Parse("a1ba39cc-8d55-4447-b2a7-c5aad62039bf");
    private static readonly Dictionary<string, ParkingPreviewGeometry.DockDefaults> Catalog = new()
    {
        ["SavedPort"] = new(true, DockType.Gas, true, new Vector2(4, 5), Angle.FromDegrees(90)),
    };

    [Test]
    public void OnlyHullAndAnchoredPortsReachTheLoader()
    {
        var source = Parse(Snapshot);
        var result = Parse(ParkingPreviewGeometry.Build(Snapshot, Identity, Owner, Catalog));
        var entities = Entities(result);
        Assert.That(entities.Select(entity => entity.Get<ValueDataNode>("uid").Value), Is.EquivalentTo(new[] { "1", "2", "3" }));
        Assert.That(result.Get<MappingDataNode>("meta").Get<ValueDataNode>("entityCount").Value, Is.EqualTo("3"));
        Assert.That(result.Get<SequenceDataNode>("entities").Cast<MappingDataNode>().Select(group => group.Get<ValueDataNode>("proto").Value), Is.All.Empty);
        var grid = Components(entities.Single(entity => entity.Get<ValueDataNode>("uid").Value == "1"));
        var originalGrid = Components(Entities(source).Single(entity => entity.Get<ValueDataNode>("uid").Value == "1"));
        Assert.That(grid["MapGrid"]["chunks"].ToString(), Is.EqualTo(originalGrid["MapGrid"]["chunks"].ToString()));
        Assert.That(grid["MapGrid"].Get<ValueDataNode>("canSplit").Value, Is.EqualTo("false"));
        Assert.That(result["tilemap"].ToString(), Is.EqualTo(source["tilemap"].ToString()));
        Assert.That(grid.Keys, Is.EquivalentTo(new[] { "MetaData", "Transform", "MapGrid", "Broadphase", "Physics", "Fixtures", "Shuttle", "ParkingShuttle" }));
        Assert.That(grid["ParkingShuttle"].Children.Keys, Is.EquivalentTo(new[] { "type", "identity", "owner" }));
        Assert.That(grid["Fixtures"].Count, Is.EqualTo(1), "Saved item and hull fixture objects must not be deserialized; tile collision is regenerated.");
        var output = result.ToString();
        Assert.That(output, Does.Not.Contain("ContainerContainer").And.Not.Contain("Solution").And.Not.Contain("PowerCellHigh")
            .And.Not.Contain("GridAtmosphere").And.Not.Contain("unregistered-payload").And.Not.Contain("ReagentData"));

        var inherited = Components(entities.Single(entity => entity.Get<ValueDataNode>("uid").Value == "2"));
        Assert.That(inherited.Keys, Is.EquivalentTo(new[] { "MetaData", "Transform", "Docking" }));
        Assert.That(inherited["Transform"].Get<ValueDataNode>("anchored").Value, Is.EqualTo("true"));
        Assert.That(inherited["Transform"].Get<ValueDataNode>("pos").Value, Is.EqualTo("4,5"));
        Assert.That(inherited["Docking"].Get<ValueDataNode>("dockType").Value, Is.EqualTo("Gas"));
        Assert.That(inherited["Docking"].Get<ValueDataNode>("receiveOnly").Value, Is.EqualTo("true"));
        var overridden = Components(entities.Single(entity => entity.Get<ValueDataNode>("uid").Value == "3"));
        Assert.That(overridden["Transform"].Get<ValueDataNode>("pos").Value, Is.EqualTo("2.5,1.5"));
        Assert.That(overridden["Transform"].Get<ValueDataNode>("rot").Value, Is.EqualTo("3.141592653589793 rad"));
        Assert.That(overridden["Docking"].Get<ValueDataNode>("dockType").Value, Is.EqualTo("Airlock"));
        Assert.That(overridden["Docking"].Has("dockedWith"), Is.False);
        Assert.That(overridden["Docking"].Has("dockJointId"), Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PreviewRejectsAnotherOwnerOrIdentity(bool changeOwner)
    {
        Assert.Throws<InvalidDataException>(() => ParkingPreviewGeometry.Build(Snapshot,
            changeOwner ? Identity : Guid.NewGuid(), changeOwner ? Guid.NewGuid() : Owner, Catalog));
    }

    [Test]
    public void SnapshotWithoutAnchoredPortsFailsBeforeAllocatingEntities()
    {
        var catalog = new Dictionary<string, ParkingPreviewGeometry.DockDefaults>
        {
            ["SavedPort"] = Catalog["SavedPort"] with { Anchored = false },
        };
        Assert.Throws<InvalidDataException>(() => ParkingPreviewGeometry.Build(Snapshot, Identity, Owner, catalog));
    }

    private static MappingDataNode Parse(string yaml) => (MappingDataNode)DataNodeParser.ParseYamlStream(new StringReader(yaml)).Single().Root;
    private static MappingDataNode[] Entities(MappingDataNode root) => root.Get<SequenceDataNode>("entities").Cast<MappingDataNode>()
        .SelectMany(group => group.Get<SequenceDataNode>("entities").Cast<MappingDataNode>()).ToArray();
    private static Dictionary<string, MappingDataNode> Components(MappingDataNode entity) => entity.Get<SequenceDataNode>("components")
        .Cast<MappingDataNode>().ToDictionary(component => component.Get<ValueDataNode>("type").Value);

    // The equipment deliberately contains invalid/untyped polymorphic data and an unknown prototype.
    private const string Snapshot = """
        meta: {format: 7, category: Grid, engineVersion: 292.0.2, entityCount: 7}
        grids: [1]
        maps: []
        orphans: [1]
        nullspace: []
        tilemap: {0: Space, 1: Plating}
        entities:
        - proto: ''
          entities:
          - uid: 1
            components:
            - type: MapGrid
              tileSize: 1
              canSplit: true
              chunks: {"0,0": {ind: "0,0", size: 16, version: 7, tiles: AAABBB}}
            - type: GridAtmosphere
              data: invalid-atmosphere
            - type: Fixtures
              fixtures: {broken: {shape: {vertices: [invalid], radius: invalid}}}
            - type: ParkingShuttle
              identity: 506E589B-BC5F-4583-A697-DD4507A0604A
              owner: A1BA39CC-8D55-4447-B2A7-C5AAD62039BF
              originalItems: {corrupt: invalid}
        - proto: SavedPort
          entities:
          - uid: 2
            components:
            - type: Transform
              parent: 1
            - type: ContainerContainer
              containers: {board: {ents: [6]}}
          - uid: 3
            components:
            - type: Transform
              parent: 1
              pos: 2.5,1.5
              rot: 3.141592653589793 rad
            - type: Docking
              dockType: Airlock
              receiveOnly: false
              dockedWith: 999
              dockJointId: stale-runtime-joint
          - uid: 4
            components:
            - type: Transform
              parent: 1
              anchored: false
          - uid: 7
            missingComponents: [Docking]
            components:
            - type: Transform
              parent: 1
        - proto: PowerCellHigh
          entities:
          - uid: 5
            components:
            - type: Transform
              parent: 1
            - type: Solution
              data: [{ReagentData: invalid}]
            - type: Solution
              data: malformed-duplicate-payload-component
        - proto: unregistered-payload
          entities:
          - uid: 6
            components:
            - type: ContainerContainer
              containers: {disposals: {ents: []}}
        """;
}
