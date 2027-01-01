#nullable enable annotations

using System;
using System.Linq;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Server.Nutrition.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.Components.SolutionManager;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class FoodFreshnessCoreTests
{
    [Test]
    public async Task RefrigeratedRoomPausesFreshnessButVacuumDoesNotAndFreezerStillProtects()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var atmos = e.System<AtmosphereSystem>();
            var transform = e.System<SharedTransformSystem>();
            var freshness = e.System<FoodFreshnessSystem>();
            var containers = e.System<SharedContainerSystem>();
            atmos.SetSafeGridAtmosphere(map.Grid.Owner);
            var fruit = e.SpawnAttachedTo("FoodTomato", map.GridCoords);
            var timer = e.GetComponent<FoodFreshnessTimerComponent>(fruit);
            var tile = transform.GetGridTilePositionOrDefault(fruit);

            void SetRoom(float kelvin, float pressure)
            {
                var air = new GasMixture(Atmospherics.CellVolume) { Temperature = kelvin };
                air.SetMoles(Gas.Nitrogen, pressure * air.Volume / (Atmospherics.R * kelvin));
                atmos.SetInitialTileAtmosphere(map.Grid.Owner, [tile], air);
                var actual = atmos.GetTileMixture(fruit, excite: false);
                Assert.That(actual, Is.Not.Null);
                Assert.That(actual!.Temperature, Is.EqualTo(kelvin).Within(.01f));
                Assert.That(actual.Pressure, Is.EqualTo(pressure).Within(.01f));
            }

            void Check(int minutes, bool cold)
            {
                Assert.That(freshness.TryReadRemaining(fruit, out var remaining), Is.True);
                Assert.That(remaining, Is.EqualTo(TimeSpan.FromMinutes(minutes)));
                Assert.That(timer.Cold, Is.EqualTo(cold));
            }

            SetRoom(295f, 101f);
            Check(120, false);
            timer.LastSample -= TimeSpan.FromMinutes(10);
            // The first cold reading must still charge time spent in a warm room.
            SetRoom(235f, 101f);
            Check(110, true);
            timer.LastSample -= TimeSpan.FromMinutes(30);
            Check(110, true);

            SetRoom(295f, 101f);
            Check(110, false);
            timer.LastSample -= TimeSpan.FromMinutes(5);
            Check(105, false);

            SetRoom(Atmospherics.TCMB, 0f);
            Check(105, false);
            timer.LastSample -= TimeSpan.FromMinutes(5);
            Check(100, false);

            // The original container mechanic remains authoritative even with
            // no ambient room pressure, including nested inventory.
            var bag = e.SpawnAttachedTo("ClothingBackpack", map.GridCoords);
            var freezer = e.SpawnAttachedTo("CrateFreezer", map.GridCoords);
            Assert.That(containers.TryGetContainer(bag, "storagebase", out var pocket), Is.True);
            Assert.That(containers.TryGetContainer(freezer, "entity_storage", out var cold), Is.True);
            Assert.That(containers.Insert(fruit, pocket!), Is.True);
            Assert.That(containers.Insert(bag, cold!), Is.True);
            Check(100, true);
            timer.LastSample -= TimeSpan.FromMinutes(30);
            Check(100, true);
            Assert.That(containers.Remove(bag, cold!), Is.True);
            Check(100, false);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task StoreFruitNestedColdAndWarmExpiryConvertExactlyOneNonFoodWaste()
    {
        await using var pair=await PoolManager.GetServerClient();
        var map=await pair.CreateTestMap();
        EntityUid fruit=EntityUid.Invalid;
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            var fresh=e.System<FoodFreshnessSystem>();
            var containers=e.System<SharedContainerSystem>();
            fruit=e.SpawnEntity("FoodTomato",map.GridCoords);
            var timer=e.GetComponent<FoodFreshnessTimerComponent>(fruit);
            Assert.That(fresh.TryReadRemaining(fruit,out var remaining),Is.True);
            Assert.That(remaining,Is.EqualTo(TimeSpan.FromMinutes(120)));

            var bag=e.SpawnEntity("ClothingBackpack",map.GridCoords);
            var freezer=e.SpawnEntity("CrateFreezer",map.GridCoords);
            Assert.That(containers.TryGetContainer(bag,"storagebase",out var pocket),Is.True);
            Assert.That(containers.TryGetContainer(freezer,"entity_storage",out var cold),Is.True);
            Assert.That(containers.Insert(fruit,pocket!),Is.True);
            timer.LastSample-=TimeSpan.FromMinutes(10);
            Assert.That(containers.Insert(bag,cold!),Is.True);
            Assert.That(timer.Cold,Is.True);
            Assert.That(timer.Remaining,Is.EqualTo(TimeSpan.FromMinutes(110)));
            timer.LastSample-=TimeSpan.FromMinutes(30);
            Assert.That(fresh.TryReadRemaining(fruit,out remaining),Is.True);
            Assert.That(remaining,Is.EqualTo(TimeSpan.FromMinutes(110)));
            Assert.That(containers.Remove(bag,cold!),Is.True);
            Assert.That(timer.Cold,Is.False);
            timer.LastSample-=TimeSpan.FromMinutes(5);
            Assert.That(fresh.TryReadRemaining(fruit,out remaining),Is.True);
            Assert.That(remaining,Is.EqualTo(TimeSpan.FromMinutes(105)));

            var morgue=e.SpawnEntity("Morgue",map.GridCoords);
            Assert.That(e.HasComponent<AntiRottingContainerComponent>(morgue),Is.True);
            Assert.That(e.HasComponent<FoodColdStorageComponent>(morgue),Is.False);
            timer.LastSample-=TimeSpan.FromMinutes(110);
            Assert.That(fresh.CanUseIngredient(fruit),Is.False, "Expiration must reject ingredients even before conversion.");
            Assert.That(fresh.TryReadRemaining(fruit,out remaining),Is.True);
            Assert.That(remaining,Is.EqualTo(TimeSpan.Zero));
        });
        await pair.RunTicksSync(120);
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            Assert.That(e.EntityExists(fruit),Is.False);
            var expired=e.EntityQueryEnumerator<ExpiredFoodComponent>();
            Assert.That(expired.MoveNext(out var waste,out _),Is.True);
            Assert.That(expired.MoveNext(out _,out _),Is.False);
            Assert.That(e.HasComponent<FoodComponent>(waste),Is.False);
            Assert.That(e.HasComponent<ProduceComponent>(waste),Is.False);
            Assert.That(e.HasComponent<SeedComponent>(waste),Is.False);
            Assert.That(e.HasComponent<SolutionContainerManagerComponent>(waste),Is.False);
            Assert.That(e.System<FoodFreshnessSystem>().CanUseIngredient(waste),Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PausedMapDoesNotConsumeWarmRemainingTimeAndNativeMeatIsUntouched()
    {
        await using var pair=await PoolManager.GetServerClient();
        var map=await pair.CreateTestMap();
        EntityUid item=EntityUid.Invalid;
        TimeSpan original=TimeSpan.Zero;
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            item=e.SpawnEntity("FoodPotato",map.GridCoords);
            var meat=e.SpawnEntity("FoodMeat",map.GridCoords);
            Assert.That(e.HasComponent<PerishableComponent>(meat),Is.True);
            Assert.That(e.HasComponent<FoodFreshnessTimerComponent>(meat),Is.False);
            Assert.That(e.System<FoodFreshnessSystem>().TryReadRemaining(item,out original),Is.True);
            e.System<SharedMapSystem>().SetPaused(map.MapId,true);
        });
        try
        {
            await pair.RunTicksSync(120);
            await pair.Server.WaitAssertion(()=>{
                var e=pair.Server.EntMan;
                var fresh=e.System<FoodFreshnessSystem>();
                Assert.That(fresh.TryReadRemaining(item,out var frozen),Is.True);
                Assert.That(frozen,Is.EqualTo(original));
                e.System<SharedMapSystem>().SetPaused(map.MapId,false);
                Assert.That(fresh.TryReadRemaining(item,out var resumed),Is.True);
                Assert.That(resumed,Is.EqualTo(original));
            });
        }
        finally
        {
            await pair.Server.WaitAssertion(()=>pair.Server.EntMan.System<SharedMapSystem>().SetPaused(map.MapId,false));
        }
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ActualHarvestShelfModifierAndOrdinaryForecastAreAppliedOnce()
    {
        await using var pair=await PoolManager.GetServerClient();
        var map=await pair.CreateTestMap();
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            var maps=e.System<PlantSelectorMapSystem>();
            // Find actual compatible species/map, not a fictional constant selector node.
            GenomeMap? foundMap=null;GenomeNode? foundNode=null;
            foreach(var species in new[] {"TomatoPlants","PotatoPlants","WheatPlants","BananaPlants","CarrotPlants",
                "OrangePlants","ApplePlants","CornPlants","AmbrosiaVulgarisPlants","CherryPlants"})
            {
                if(!maps.TryGetMap(species,out var actual)) continue;
                var node=actual.Nodes.FirstOrDefault(n=>n.PropertyId=="shelf");
                if(node is null) continue;
                foundMap=actual;foundNode=node;break;
            }
            var selected=foundMap??throw new InvalidOperationException("No shelf node in generated test maps.");
            var id=(foundNode??throw new InvalidOperationException("No shelf node.")).Id;
            var plant=e.SpawnEntity(selected.SpeciesId,map.GridCoords);
            var botany=e.System<BotanySystem>();
            // Explicit actual fresh output prevents relying on a mixed species' output chance.
            e.GetComponent<PlantDataComponent>(plant).ProductPrototypes=["FoodTomato"];
            var state=e.EnsureComponent<PlantSelectorStateComponent>(plant);
            state.RoundSeed=selected.RoundSeed;state.SpeciesId=selected.SpeciesId;state.OwnedNodes.Add(id);
            Assert.That(GameGenomeAdapter.TryRead(botany,e,plant,selected.SpeciesId,out var baseline),Is.True);
            Assert.That(baseline!.Stats.FreshnessMinutes,Is.EqualTo(120m));
            Assert.That(GameGenomeAdapter.Forecast(baseline,selected,LearnedGenome.ForMap(selected,state.OwnedNodes)).Projected.FreshnessMinutes,Is.EqualTo(135m));
            botany.SpawnProduce(plant,map.GridCoords,1);
            var fresh=e.System<FoodFreshnessSystem>();
            var q=e.EntityQueryEnumerator<ProduceComponent,FoodFreshnessTimerComponent>();
            Assert.That(q.MoveNext(out var fruit,out var produce,out var timer),Is.True);
            Assert.That(produce.PlantProtoId?.Id,Is.EqualTo(selected.SpeciesId));
            Assert.That(fresh.TryReadRemaining(fruit,out var remaining),Is.True);
            Assert.That(remaining,Is.EqualTo(TimeSpan.FromMinutes(135)));
            Assert.That(timer.HarvestAdjusted,Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
