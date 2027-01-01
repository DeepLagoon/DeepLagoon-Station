#nullable enable annotations

using System.Linq;
using Content.Server.Botany.Systems;
using Content.Server.Examine;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorSeedExamineTests
{
    [TestCase("yield")]
    [TestCase("pot")]
    public async Task ExaminesEffectiveDetachedPacketWithoutChangingOrdinaryGenes(string property)
    {
        await using var pair = await PoolManager.GetServerClient();
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var botany = e.System<BotanySystem>();
            var maps = e.System<PlantSelectorMapSystem>();
            GenomeMap? selected = null;
            GenomeNode? node = null;
            PlantDataComponent? data = null;
            foreach (var species in new[] { "AmbrosiaDeusPlants", "TomatoPlants", "PotatoPlants", "WheatPlants", "BananaPlants", "CarrotPlants", "CornPlants" })
            {
                if (!maps.TryGetMap(species, out var map) ||
                    !botany.TryGetPlantComponent<PlantDataComponent>(null, species, out data))
                    continue;
                node = map.Nodes.FirstOrDefault(n => n.Kind == NodeKind.Minor && n.PropertyId == property);
                if (node == null)
                    continue;
                selected = map;
                break;
            }

            if (selected == null || node == null || data == null)
            {
                Assert.Ignore("No suitable generated minor characteristic in the seed fixtures.");
                return;
            }

            var packet = e.SpawnEntity(data.PacketPrototype, testMap.GridCoords);
            var plain = e.SpawnEntity(data.PacketPrototype, testMap.GridCoords);
            var seed = e.GetComponent<SeedComponent>(packet);
            Assert.That(seed.PlantProtoId.Id, Is.EqualTo(selected.SpeciesId));
            var snapshot = botany.EnsureEditableSeedSnapshot((packet, seed))!.Value;
            var genes = e.GetComponent<PlantComponent>(snapshot);
            var ordinaryYield = genes.Yield;
            var ordinaryPotency = genes.Potency;
            var state = e.System<PlantSelectorStateSystem>().BindToMap(snapshot, selected.RoundSeed, selected.SpeciesId);
            state.OwnedNodes.Add(node.Id);

            var stats = e.System<PlantSystem>().GetOperationalStats(snapshot, seed.PlantProtoId);
            Assert.That(stats.AppliedSelectorState, Is.True);
            Assert.That(stats.Yield, Is.EqualTo(ordinaryYield + (property == "yield" ? 1 : 0)));
            Assert.That(stats.Potency, Is.EqualTo(ordinaryPotency + (property == "pot" ? 5 : 0)));

            var examine = e.System<ExamineSystem>();
            AssertValues(packet, stats.Yield, stats.Potency);
            AssertValues(plain, ordinaryYield, ordinaryPotency);
            Assert.That(e.GetComponent<SeedComponent>(plain).PlantData, Is.Null);
            Assert.That(genes.Yield, Is.EqualTo(ordinaryYield));
            Assert.That(genes.Potency, Is.EqualTo(ordinaryPotency));
            Assert.That(state.OwnedNodes, Does.Contain(node.Id));

            // Stale selection is ignored by exactly the same server operational query.
            state.RoundSeed = "expired-test-round";
            AssertValues(packet, ordinaryYield, ordinaryPotency);
            state.RoundSeed = selected.RoundSeed;

            // An orphaned/foreign snapshot is not this packet's genetics.
            e.System<SharedTransformSystem>().SetParent(snapshot, plain);
            AssertValues(packet, ordinaryYield, ordinaryPotency);
            Assert.That(genes.Yield, Is.EqualTo(ordinaryYield));
            Assert.That(genes.Potency, Is.EqualTo(ordinaryPotency));

            void AssertValues(EntityUid uid, int yield, float potency)
            {
                var text = examine.GetExamineText(uid, uid).ToString();
                Assert.That(text, Does.Contain(FormattedMessage.FromMarkupOrThrow(
                    Loc.GetString("seed-component-plant-yield-text", ("seedYield", yield))).ToString()));
                Assert.That(text, Does.Contain(FormattedMessage.FromMarkupOrThrow(
                    Loc.GetString("seed-component-plant-potency-text", ("seedPotency", potency))).ToString()));
            }
        });
        await pair.CleanReturnAsync();
    }
}
