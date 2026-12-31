using System;
using System.Collections.Generic;
using System.Linq;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Shared.Atmos;
using Content.Shared.Botany;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantExperimentLifecycleTests
{
    [Test]
    public async Task PausedMapDoesNotContributeToVacuumExposure()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<SharedMapSystem>();
            var atmos = e.System<AtmosphereSystem>();
            var transform = e.System<SharedTransformSystem>();
            var trays = e.System<PlantTraySystem>();
            var plants = e.System<PlantSystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("LilyPlants", map.GridCoords);
            trays.PlantingPlantInTray(tray, plant);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            var timing = pair.Server.Timing;
            var oldBase = timing.TimeBase;
            var start = timing.CurTime;
            holder.LastCycle = start - holder.CycleDelay;

            // Same actual vacuum condition as the native full-route test.
            // Advance the clock deterministically, without an artificial
            // species change or increment of experiment progress.
            atmos.SetSafeGridAtmosphere(map.Grid.Owner);
            atmos.SetInitialTileAtmosphere(map.Grid.Owner, [transform.GetGridTilePositionOrDefault(tray)],
                new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.TCMB });
            Assert.That(atmos.GetContainingMixture(plant, true)!.TotalMoles, Is.Zero);

            void Advance(int seconds) => timing.TimeBase = (start + TimeSpan.FromSeconds(seconds), timing.CurTick);
            void Cycle(int seconds)
            {
                Advance(seconds);
                var trayTick = new TrayUpdateEvent();
                e.EventBus.RaiseLocalEvent(tray, ref trayTick);
                plants.UpdatePlant(plant);
                experiments.Update(0);
            }

            try
            {
                for (var seconds = 0; seconds <= 60; seconds += 15)
                {
                    Cycle(seconds);
                    Assert.That(data.PlantEntity, Is.EqualTo(plant));
                }
                maps.SetPaused(map.MapId, true);
                Assert.That(e.GetComponent<MetaDataComponent>(plant).EntityPaused, Is.True);
                Advance(240); // 180 seconds passed globally, none for this plant.
                experiments.Update(0);
                Assert.That(data.PlantEntity, Is.EqualTo(plant));
                maps.SetPaused(map.MapId, false);
                Assert.That(e.GetComponent<MetaDataComponent>(plant).EntityPaused, Is.False);

                for (var seconds = 255; seconds <= 360; seconds += 15)
                {
                    Cycle(seconds);
                    if (seconds < 360)
                        Assert.That(data.PlantEntity, Is.EqualTo(plant), "Paused time must not satisfy the 180-second exposure.");
                }
                Assert.That(data.PlantEntity, Is.Not.EqualTo(plant));
                Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                    Is.EqualTo("SpacemansTrumpetPlants"));
            }
            finally
            {
                maps.SetPaused(map.MapId, false);
                timing.TimeBase = oldBase;
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task QueuedOneShotExperimentWaitsForMapResume()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<SharedMapSystem>();
            var experiments = e.System<PlantExperimentSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var banana = e.SpawnEntity("BananaPlants", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, banana);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            var ev = new PlantReagentMetabolizedEvent("Nothing", 10f, 10f);
            for (var i = 0; i < 100; i++)
                e.EventBus.RaiseLocalEvent(banana, ref ev);
            Assert.That(data.PlantEntity, Is.EqualTo(banana)); // queued, not yet committed
            try
            {
                maps.SetPaused(map.MapId, true);
                Assert.That(e.GetComponent<MetaDataComponent>(banana).EntityPaused, Is.True);
                for (var i = 0; i < 3; i++)
                    experiments.Update(0);
                Assert.That(data.PlantEntity, Is.EqualTo(banana));
                maps.SetPaused(map.MapId, false);
                experiments.Update(0);
                Assert.That(data.PlantEntity, Is.Not.EqualTo(banana));
                Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                    Is.EqualTo("MimanaPlants"), "No additional dose is required after unpausing.");
            }
            finally
            {
                maps.SetPaused(map.MapId, false);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DeathAndTerminationClearOnlyThatPlantsExperiments()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var trays = e.System<PlantTraySystem>();
            var experiments = e.System<PlantExperimentSystem>();

            EntityUid Plant()
            {
                var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
                var plant = e.SpawnEntity("BananaPlants", map.GridCoords);
                trays.PlantingPlantInTray(tray, plant);
                return plant;
            }

            void Dose(EntityUid plant, int amount)
            {
                var dose = new PlantReagentMetabolizedEvent("Nothing", 10f, 10f);
                for (var i = 0; i < amount; i++)
                    e.EventBus.RaiseLocalEvent(plant, ref dose);
            }

            int Read(EntityUid plant)
            {
                var readings = new List<AnalyzerExperimentReading>();
                var query = new PlantExperimentReadingsQueryEvent(readings);
                e.EventBus.RaiseLocalEvent(plant, ref query);
                return readings.Single(r => r.Kind == PlantExperimentKind.Nothing).CompletedCount;
            }

            var dying = Plant();
            var deleted = Plant();
            var survivor = Plant();
            Dose(dying, 2);
            Dose(deleted, 3);
            Dose(survivor, 4);
            Assert.That((Read(dying), Read(deleted), Read(survivor)), Is.EqualTo((2, 3, 4)));

            // Dead/terminated entities cannot be scanned, so also check the backed
            // state: an empty analyzer result alone would not detect leaked entries.
            e.System<PlantHolderSystem>().KillPlant(dying);
            Assert.That(experiments.GetProgress(dying, "DLMimana"), Is.Null);
            Assert.That((Read(deleted), Read(survivor)), Is.EqualTo((3, 4)));

            e.DeleteEntity(dying); // second cleanup of the same UID
            e.DeleteEntity(deleted); // termination without a preceding death
            Assert.That(experiments.GetProgress(deleted, "DLMimana"), Is.Null);
            Dose(survivor, 1);
            Assert.That(Read(survivor), Is.EqualTo(5));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HotReloadedRuleCannotCommitAnOldQueuedMutationOrReuseOldDose()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var prototype = pair.Server.ResolveDependency<IPrototypeManager>();
            void Rule(int quantity)
            {
                var changed = new Dictionary<Type, HashSet<string>>();
                prototype.LoadString($"""
                    - type: plantExperimentRule
                      id: DLPauseReloadTest
                      source: TomatoPlants
                      target: BloodTomatoPlants
                      kind: Nothing
                      quantity: {quantity}
                    """, overwrite: true, changed: changed);
                prototype.ReloadPrototypes(changed);
            }
            Rule(2);
            var experiment = e.System<PlantExperimentSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var tomato = e.SpawnEntity("TomatoPlants", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, tomato);
            var data = e.GetComponent<PlantTrayComponent>(tray);
            var ev = new PlantReagentMetabolizedEvent("Nothing", 10f, 10f);
            e.EventBus.RaiseLocalEvent(tomato, ref ev);
            e.EventBus.RaiseLocalEvent(tomato, ref ev); // queued under the old rule
            Rule(3);
            experiment.Update(0);
            Assert.That(data.PlantEntity, Is.EqualTo(tomato));
            for (var i = 0; i < 3; i++)
            {
                e.EventBus.RaiseLocalEvent(tomato, ref ev);
                experiment.Update(0);
                if (i < 2)
                    Assert.That(data.PlantEntity, Is.EqualTo(tomato), "Old rule samples cannot contribute to replacement experiment.");
            }
            Assert.That(data.PlantEntity, Is.Not.EqualTo(tomato));
            Assert.That(e.GetComponent<MetaDataComponent>(data.PlantEntity!.Value).EntityPrototype!.ID,
                Is.EqualTo("BloodTomatoPlants"));
        });
        await pair.CleanReturnAsync();
    }
}
