using System.Reflection;
using System.Collections.Generic;
using Content.Server.Xenoarchaeology.XenoArtifacts;
using Content.Shared.FixedPoint;
using NUnit.Framework;
using Robust.Shared.IoC;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.UnitTesting;

namespace Content.Tests.Server;

[TestFixture]
public sealed class ArtifactNodeSerializationTests : RobustUnitTest
{
    protected override Assembly[] GetContentAssemblies() =>
        [typeof(ArtifactNode).Assembly, typeof(Content.Shared.Entry.EntryPoint).Assembly];

    [OneTimeSetUp]
    public void InitializeSerialization() => IoCManager.Resolve<ISerializationManager>().Initialize();

    [Test]
    public void LegacyArtifactCountersAndChemicalsSurviveSerializationAndCopy()
    {
        var manager = IoCManager.Resolve<ISerializationManager>();
        var node = new MappingDataNode
        {
            { "id", new ValueDataNode("17") },
            { "depth", new ValueDataNode("3") },
            { "discovered", new ValueDataNode("true") },
            { "trigger", new ValueDataNode("testTrigger") },
            { "effect", new ValueDataNode("testEffect") },
            { "nodeData", new MappingDataNode
                {
                    { "nodeDataSpawnAmount", new ValueDataNode("7") { Tag = "!type:Int32" } },
                    { "nodeDataVolumeSpawned", new ValueDataNode("12.34") { Tag = "!type:FixedPoint2" } },
                    { "nodeDataChemicalList", new SequenceDataNode(new List<string> { "Water", "Plasma" }) { Tag = "!type:List`1" } }
                }
            }
        };
        var read = manager.Read<ArtifactNode>(node, notNullableOverride: true);
        void Check(ArtifactNode value)
        {
            Assert.That(value.Id, Is.EqualTo(17));
            Assert.That(value.Depth, Is.EqualTo(3));
            Assert.That(value.Discovered, Is.True);
            Assert.That(value.NodeData["nodeDataSpawnAmount"], Is.TypeOf<int>().And.EqualTo(7));
            Assert.That(value.NodeData["nodeDataVolumeSpawned"], Is.EqualTo(FixedPoint2.New(12.34)));
            Assert.That(value.NodeData["nodeDataChemicalList"], Is.EqualTo(new[] { "Water", "Plasma" }));
        }
        Check(read);
        var saved = manager.WriteValue(read, alwaysWrite: true, notNullableOverride: true);
        Check(manager.Read<ArtifactNode>(saved, notNullableOverride: true));
        var copy = manager.CreateCopy(read);
        ((List<string>)copy.NodeData["nodeDataChemicalList"]).Clear();
        Check(read);
        Assert.That(((MappingDataNode)node["nodeData"])["nodeDataSpawnAmount"].Tag, Is.EqualTo("!type:Int32"),
            "Reading must not strip type tags from the caller's saved YAML.");
    }

}
