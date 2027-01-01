#nullable enable annotations

using System;
using System.Linq;
using System.Reflection;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorHarvestSynergyTests
{
    [Test]
    public async Task LastHarvestAndRegenerationProduceNineAndPermitAnotherNativeHarvest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<PlantSelectorMapSystem>();
            // The game intentionally assigns a Guid round seed. Scope a deterministic
            // sequence to this fixture, letting the real map system build its own cache.
            using var fixedRound = new FixedRound(maps);
            var (map, last, regen) = fixedRound.FindCombo("PotatoPlants");
            var tray = e.SpawnEntity("hydroponicsTray", testMap.GridCoords);
            var plant = e.SpawnEntity(map.SpeciesId, testMap.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            var plants = e.System<PlantSystem>();
            var genes = e.GetComponent<PlantComponent>(plant);
            plants.AdjustYield(plant, 6 - genes.Yield);
            plants.AdjustMaturation(plant, 1 - genes.Maturation);
            plants.AdjustProduction(plant, 1 - genes.Production);
            plants.AdjustLifespan(plant, 1000);
            Assert.That(genes.Yield, Is.EqualTo(6));
            Assert.That(genes.Maturation, Is.EqualTo(1));
            Assert.That(genes.Production, Is.EqualTo(1));
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.Age = 20;
            holder.ReadyForHarvest = true;
            holder.YieldMod = 1;
            holder.SkipAging = 100;
            var nativeHarvest = e.GetComponent<PlantHarvestComponent>(plant);
            Assert.That(nativeHarvest.HarvestRepeat, Is.EqualTo(HarvestType.NoRepeat));

            var state = e.System<PlantSelectorStateSystem>().BindToMap(plant, map.RoundSeed, map.SpeciesId);
            state.OwnedNodes.Add(last.Id);
            var lastOnly = plants.GetOperationalStats(plant);
            Assert.That(lastOnly.AppliedSelectorState, Is.True);
            Assert.That(lastOnly.Yield, Is.EqualTo(15));
            Assert.That(lastOnly.HarvestMode, Is.EqualTo(HarvestType.NoRepeat));
            // Learn in reverse catalogue order: catalogue priority, not selection order,
            // makes regeneration cancel one-shot harvest while both yield multipliers remain.
            state.OwnedNodes.Clear();
            state.OwnedNodes.Add("root");
            state.OwnedNodes.Add(regen.Id);
            state.OwnedNodes.Add(last.Id);
            var combined = plants.GetOperationalStats(plant);
            Assert.That(combined.AppliedSelectorState, Is.True);
            Assert.That(combined.Yield, Is.EqualTo(9)); // 6 * 2.5 * 0.6
            Assert.That(combined.HarvestMode, Is.EqualTo(HarvestType.Repeat));

            var harvest = e.System<PlantHarvestSystem>();
            var limit = e.System<HarvestLimitSystem>();
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            var previousLimit = limit.Limit;
            var before = limit.LooseOnGrid(testMap.Grid);
            try
            {
                config.SetCVar(HarvestCVars.GridLimit, before + 20);
                harvest.DoHarvest(plant, plant);
                Assert.That(limit.LooseOnGrid(testMap.Grid), Is.EqualTo(before + 9));
                Assert.That(e.IsQueuedForDeletion(plant), Is.False);
                Assert.That(holder.Dead, Is.False);
                Assert.That(holder.ReadyForHarvest, Is.False);
                Assert.That(e.HasComponent<PendingHarvestComponent>(plant), Is.False);
                Assert.That(limit.ReadCompletedHarvests(plant), Is.EqualTo(1));
                Assert.That(e.GetComponent<PlantTrayComponent>(tray).PlantEntity, Is.EqualTo(plant));

                // A native growth tick must ready the next harvest, not a manual readiness flag.
                holder.Age = holder.LastHarvest + 2; // Lagoon production=1 uses age difference >1.
                plants.UpdatePlant(plant, force: true);
                Assert.That(holder.ReadyForHarvest, Is.True);
                harvest.DoHarvest(plant, plant);
                Assert.That(limit.LooseOnGrid(testMap.Grid), Is.EqualTo(before + 18));
                Assert.That(e.IsQueuedForDeletion(plant), Is.False);
                Assert.That(holder.Dead, Is.False);
                Assert.That(holder.ReadyForHarvest, Is.False);
                Assert.That(limit.ReadCompletedHarvests(plant), Is.EqualTo(2));
                Assert.That(genes.Yield, Is.EqualTo(6));
                Assert.That(nativeHarvest.HarvestRepeat, Is.EqualTo(HarvestType.NoRepeat));
            }
            finally
            {
                config.SetCVar(HarvestCVars.GridLimit, previousLimit);
            }
        });
        await pair.CleanReturnAsync();
    }

    // Test-only scope, because the production map system intentionally has no public
    // seed override. The actual BuildRound/TryGetMap and effect catalogue remain intact.
    private sealed class FixedRound : IDisposable
    {
        private readonly PlantSelectorMapSystem _maps;
        private readonly FieldInfo _cache;
        private readonly FieldInfo _seed;
        private readonly object? _oldCache;
        private readonly object? _oldSeed;

        public FixedRound(PlantSelectorMapSystem maps)
        {
            _maps = maps;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            _cache = typeof(PlantSelectorMapSystem).GetField("_round", flags)
                ?? throw new InvalidOperationException("Map cache field changed.");
            _seed = typeof(PlantSelectorMapSystem).GetField("_roundSeed", flags)
                ?? throw new InvalidOperationException("Map seed field changed.");
            _oldCache = _cache.GetValue(maps);
            _oldSeed = _seed.GetValue(maps);
        }

        public (GenomeMap Map, GenomeNode Last, GenomeNode Regen) FindCombo(string species)
        {
            for (var i = 0; i < 64; i++)
            {
                _cache.SetValue(_maps, null);
                _seed.SetValue(_maps, FormattableString.Invariant($"selector-harvest-synergy-{i}"));
                if (!_maps.TryGetMap(species, out var map))
                    break;
                var last = map.Nodes.FirstOrDefault(n => n.Kind == NodeKind.Keystone && n.PropertyId == "last");
                var regen = map.Nodes.FirstOrDefault(n => n.Kind == NodeKind.Keystone && n.PropertyId == "regen");
                if (last != null && regen != null)
                    return (map, last, regen);
            }
            throw new InvalidOperationException("No fixed seed exposes both actual keystones for the potato fixture.");
        }

        public void Dispose()
        {
            _seed.SetValue(_maps, _oldSeed);
            _cache.SetValue(_maps, _oldCache);
        }
    }
}
