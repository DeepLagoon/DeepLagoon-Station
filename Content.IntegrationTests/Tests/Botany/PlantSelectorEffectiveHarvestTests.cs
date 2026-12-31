#nullable enable annotations

using System.Linq;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorEffectiveHarvestTests
{
    [Test]
    public async Task EffectiveYieldOnlyChangesFreshBatchNotOrdinaryGenesOrPendingCount()
    {
        await using var pair = await PoolManager.GetServerClient();
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<PlantSelectorMapSystem>();
            // Use an actual generated property; test setup represents one already purchased node.
            GenomeMap? selected = null;
            GenomeNode? node = null;
            foreach (var species in new[] { "TomatoPlants", "PotatoPlants", "WheatPlants", "BananaPlants",
                         "AmbrosiaVulgarisPlants", "AmbrosiaDeusPlants", "CoffeePlants", "CarrotPlants", "CornPlants" })
            {
                if (!maps.TryGetMap(species, out var map))
                    continue;
                node = map.Nodes.FirstOrDefault(n => n.Kind == NodeKind.Minor && n.PropertyId == "yield");
                if (node is null)
                    continue;
                selected = map;
                break;
            }
            if (selected is null || node is null)
            {
                Assert.Ignore("This random round has no ordinary yield node in the produce fixtures.");
                return;
            }

            var tray = e.SpawnEntity("hydroponicsTray", testMap.GridCoords);
            var plant = e.SpawnEntity(selected.SpeciesId, testMap.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.Age = 20;
            holder.ReadyForHarvest = true;
            holder.YieldMod = 1;
            var genes = e.GetComponent<PlantComponent>(plant);
            var ordinaryYield = genes.Yield;
            var state = e.System<PlantSelectorStateSystem>().BindToMap(plant, selected.RoundSeed, selected.SpeciesId);
            state.OwnedNodes.Add(node.Id);

            var effective = e.System<PlantSelectorEffectiveStatsSystem>();
            Assert.That(effective.TryGetStats(plant, selected.SpeciesId, out var stats), Is.True);
            Assert.That(stats.Yield, Is.EqualTo(ordinaryYield + 1));
            Assert.That(genes.Yield, Is.EqualTo(ordinaryYield));

            var limit = e.System<HarvestLimitSystem>();
            var harvest = e.System<PlantHarvestSystem>();
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            var previousLimit = limit.Limit;
            try
            {
                config.SetCVar(HarvestCVars.GridLimit, 1);
                harvest.DoHarvest(plant, plant);
                Assert.That(limit.LooseOnGrid(testMap.Grid), Is.EqualTo(1));
                var pending = e.GetComponent<PendingHarvestComponent>(plant);
                Assert.That(pending.Products, Has.Count.EqualTo(ordinaryYield));
                Assert.That(e.GetComponent<PlantComponent>(pending.Genetics).Yield, Is.EqualTo(ordinaryYield));
                Assert.That(genes.Yield, Is.EqualTo(ordinaryYield));

                // Even if selector state/base changes before retry, the already-rolled crop is fixed.
                state.OwnedNodes.Clear();
                state.OwnedNodes.Add("root");
                e.System<PlantSystem>().AdjustYield(plant, 20);
                config.SetCVar(HarvestCVars.GridLimit, ordinaryYield + 2);
                harvest.DoHarvest(plant, plant);
                Assert.That(e.HasComponent<PendingHarvestComponent>(plant), Is.False);
                Assert.That(limit.LooseOnGrid(testMap.Grid), Is.EqualTo(ordinaryYield + 1));
                foreach (var marker in e.EntityQuery<GrownHarvestProductComponent>()
                             .Where(m => m.CountedGrid == testMap.Grid.Owner))
                {
                    var snapshot = e.GetComponent<ProduceComponent>(marker.Owner).PlantData!.Value;
                    Assert.That(e.GetComponent<PlantComponent>(snapshot).Yield, Is.EqualTo(ordinaryYield));
                }
            }
            finally
            {
                config.SetCVar(HarvestCVars.GridLimit, previousLimit);
            }
        });
        await pair.CleanReturnAsync();
    }
}
