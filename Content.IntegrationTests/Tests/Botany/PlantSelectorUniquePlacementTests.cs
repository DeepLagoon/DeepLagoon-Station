using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client.Botany.UI;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Botany.Components;
using Robust.Client.UserInterface;
using Robust.Shared.Configuration;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorUniquePlacementTests
{
    [Test]
    public void DetachedUniqueNodesOccupySeparateCornersAndPreserveOrdinaryGraph()
    {
        foreach (var species in new[] { "TomatoPlants", "WheatPlants", "AmbrosiaDeusPlants", "BananaPlants", "DLBumanPlants" })
        for (var seed = 0; seed < 100; seed++)
        {
            var ordinary = GenomeMapGenerator.Generate("qa-" + seed, species, [], EffectCatalog.GeneratorProperties);
            var map = GenomeUniqueLeaves.AttachConfiguredLeaves(ordinary,
                [new("selfharvest", NodeKind.Unique), new("sleep", NodeKind.Unique), new("synthesis", NodeKind.Unique)]);
            var outer = ordinary.Nodes.Max(n => n.Position.Radius);
            var unique = map.Nodes.Where(n => n.Kind == NodeKind.Unique).ToArray();
            Assert.That(unique, Has.Length.EqualTo(3));
            Assert.That(map.Edges, Is.EqualTo(ordinary.Edges));
            Assert.That(map.Nodes.Where(n => n.Kind != NodeKind.Unique), Is.EqualTo(ordinary.Nodes));
            var points = unique.Select(n => SelectorGenomeMapControl.FromPolar(n.Position.AngleTenths, n.Position.Radius)).ToArray();
            Assert.That(points.All(p => MathF.Abs(p.X) > outer && MathF.Abs(p.Y) > outer), Is.True,
                "Distinct corners must sit outside the ordinary graph's bounding circle: " + species + "/" + seed);
            Assert.That(points.Select(p => (MathF.Sign(p.X), MathF.Sign(p.Y))).Distinct().Count(), Is.EqualTo(3));
            Assert.That(map.Edges.Any(e => unique.Any(n => n.Id == e.From || n.Id == e.To)), Is.False);
        }
    }

    [TestCase(1280, 720, 1f)]
    [TestCase(1366, 768, 1.25f)]
    [TestCase(1024, 768, 1.5f)]
    public async Task AllThreeUniqueNodesAreDrawnInsideSameMapAtFit(int width, int height, float scale)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        GenomeMap graph = default!;
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(pair.Server.EntMan.System<PlantSelectorMapSystem>().TryGetMap("TomatoPlants", out var map), Is.True);
            graph = map!;
        });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var ui = client.ResolveDependency<IUserInterfaceManager>();
            ui.RootControl.DisableAutoScaling = true;
            client.ResolveDependency<IConfigurationManager>().SetCVar(Robust.Shared.CVars.DisplayUIScale, scale);
            var viewport = new Vector2(width / scale, height / scale);
            ui.WindowRoot.Measure(viewport);
            ui.WindowRoot.Arrange(UIBox2.FromDimensions(Vector2.Zero, viewport));
            using var window = new PlantSelectorWindow();
            window.Open(Vector2.Zero);
            var stats = new GamePlantStats(3, 10, 10, 4, 25, 100, null, null, null, HarvestType.Repeat, false);
            var baseline = new GameGenomeBaseline(graph.SpeciesId, null, stats, []);
            window.SetSnapshot(new("visual", "sample", "revision", 1, graph, "Tomato", baseline, stats,
                2, 1, 0, ["root"], 120, true));
            window.Measure(window.SetSize);
            window.Arrange(UIBox2.FromDimensions(Vector2.Zero, window.SetSize));
            var map = (SelectorGenomeMapControl)typeof(PlantSelectorWindow).GetField("_map",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            map.ResetView();
            var nodes = (SelectorMapNode[])typeof(SelectorGenomeMapControl).GetField("_drawOrder",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(map)!;
            var unique = nodes.Where(n => n.Id.StartsWith("unique-")).ToArray();
            Assert.That(unique, Has.Length.EqualTo(3), "Each unique node must be drawn on the shared field.");
            var screen = typeof(SelectorGenomeMapControl).GetMethod("Screen", BindingFlags.Instance | BindingFlags.NonPublic)!;
            foreach (var node in unique)
            {
                var point = (Vector2)screen.Invoke(map, [node.Position])!;
                Assert.That(point.X, Is.InRange(12f, map.PixelWidth - 12f), node.Id);
                Assert.That(point.Y, Is.InRange(12f, map.PixelHeight - 12f), node.Id);
            }
            window.Close();
        });
        await pair.CleanReturnAsync();
    }
}
