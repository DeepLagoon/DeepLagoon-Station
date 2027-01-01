using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Botany.Systems;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Botany;

/// <summary>
/// A bounded opt-in native lifecycle diagnostic, not a paced AI/SPS stress test.
/// Real server ticks with accelerated one-second clock steps exercise the normal
/// scheduled auto-harvest and the ordinary one-second passive damage system.
/// No manual harvest, forced growth, direct damage, or direct meat spawns.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class KillerTomatoPassiveLifecycleProfileTests
{
    [TestCase(1, false)]
    [TestCase(5, false)]
    [TestCase(10, false)]
    [TestCase(1, true)]
    [Explicit("Accelerated 390s native server lifecycle diagnostic; run alone.")]
    public async Task NativeAutoHarvestThenPassiveDestructionProducesUncountedMeat(int trayCount, bool offGrid)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Destructive = true,
            Connected = false,
            // Replay the edge-of-grid failure found in the release regression.
            ServerSeed = trayCount == 1 ? 1437892384 : null,
            ClientSeed = trayCount == 1 ? 2386541 : null
        });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var timing = server.Timing;
        var start = TimeSpan.Zero;
        var firstCohort = new HashSet<EntityUid>();
        var issuedReserve = new Dictionary<EntityUid, int>();
        var peakAlive = 0;
        var peakMobs = 0;
        var peakMeat = 0;
        var peakLoose = 0;

        await server.WaitAssertion(() =>
        {
            start = timing.CurTime;
            var e = server.EntMan;
            var maps = e.System<SharedMapSystem>();
            // Give each tray and its products real floor tiles on the same grid.
            for (var x = 0; x < 11; x++)
            for (var y = 0; y < 5; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);
            e.System<AtmosphereSystem>().SetSafeGridAtmosphere(map.Grid.Owner);

            var trays = e.System<PlantTraySystem>();
            var plants = e.System<PlantSystem>();
            for (var i = 0; i < trayCount; i++)
            {
                var pos = new Vector2((i % 5) * 2 + 0.5f, (i / 5) * 2 + 0.5f);
                var coords = new EntityCoordinates(map.Grid.Owner, pos);
                var tray = e.SpawnEntity("hydroponicsTray", coords);
                var plant = e.SpawnEntity("KillerTomatoPlants", coords);
                trays.PlantingPlantInTray(tray, plant);
                // Fixed mature/ready entry; native auto-harvest runs on the
                // next scheduled growth. A normal donor's lifespan50 only
                // prevents the unrelated old-age cutoff during this short test.
                plants.AdjustLifespan(plant, 25);
                var holder = e.GetComponent<PlantHolderComponent>(plant);
                holder.Age = 15;
                holder.LastHarvest = 15;
                holder.ReadyForHarvest = true;
                holder.LastCycle = start - holder.CycleDelay;
                holder.NextUpdate = start + TimeSpan.FromSeconds(1);
            }
            Assert.That(e.System<HarvestLimitSystem>().LooseOnGrid(map.Grid.Owner), Is.Zero);
        });

        // Each iteration advances the clock by a single second, while running
        // an actual server tick so predicted plant RNG advances with CurTick.
        // 390 ticks, not 390*60 ticks or a synthetic damage call.
        for (var elapsed = 1; elapsed <= 390; elapsed++)
        {
            await server.WaitAssertion(() =>
                timing.TimeBase = (start + TimeSpan.FromSeconds(elapsed), timing.CurTick));
            await server.WaitRunTicks(1);

            await server.WaitAssertion(() =>
            {
                var e = server.EntMan;
                var all = e.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
                var mobs = 0;
                var alive = 0;
                var meats = 0;
                var meatWithFreshness = 0;
                var meatWithRotting = 0;
                var damagedEnvironment = 0;
                var fangCents = 0;
                var liveReserveCents = 0;
                var meatOnGrid = 0;
                var solutions = e.System<SharedSolutionContainerSystem>();
                while (all.MoveNext(out var uid, out var metadata, out var transform))
                {
                    if (transform.MapUid != map.MapUid ||
                        e.IsQueuedForDeletion(uid))
                        continue;
                    if (metadata.EntityPrototype?.ID == "KillerTomatoPlants" &&
                        e.TryGetComponent<PlantHolderComponent>(uid, out var holder) &&
                        (holder.Dead || holder.ImproperHeat || holder.ImproperPressure || holder.MissingGas))
                        damagedEnvironment++;
                    if (metadata.EntityPrototype?.ID == "MobTomatoKiller")
                    {
                        mobs++;
                        if (e.TryGetComponent<RareHarvestReserveComponent>(uid, out var reserve))
                        {
                            issuedReserve.TryAdd(uid, reserve.Cents);
                            liveReserveCents += reserve.Cents;
                        }
                        if (e.GetComponent<MobStateComponent>(uid).CurrentState == MobState.Alive)
                            alive++;
                        if (elapsed == 2)
                            firstCohort.Add(uid);
                    }
                    else if (metadata.EntityPrototype?.ID == "FoodMeatTomato")
                    {
                        meats++;
                        if (transform.GridUid == map.Grid.Owner)
                            meatOnGrid++;
                        if (e.HasComponent<FoodFreshnessTimerComponent>(uid))
                            meatWithFreshness++;
                        if (e.HasComponent<PerishableComponent>(uid) || e.HasComponent<RotIntoComponent>(uid))
                            meatWithRotting++;
                        if (solutions.TryGetSolution(uid, "food", out _, out var solution))
                            fangCents += solution.GetTotalPrototypeQuantity("DLFangsap").Value;
                    }
                }
                // Hostile mobs can wander off the edge; meat can be thrown off
                // the grid too. Count the entire isolated map, not just its floor.
                // Match every issued reserve in cents against still-unspent
                // reserves and actual meat after each native server tick.
                Assert.That(liveReserveCents + fangCents, Is.EqualTo(issuedReserve.Values.Sum()),
                    $"Rare reserve must be conserved at second {elapsed}, including off-grid drops.");
                Assert.That(meatWithFreshness, Is.EqualTo(meats));
                Assert.That(meatWithRotting, Is.Zero);
                var limits = e.System<HarvestLimitSystem>();
                var metrics = limits.GetMetrics();
                var loose = limits.LooseOnGrid(map.Grid.Owner);
                peakAlive = Math.Max(peakAlive, alive);
                peakMobs = Math.Max(peakMobs, mobs);
                peakMeat = Math.Max(peakMeat, meats);
                peakLoose = Math.Max(peakLoose, loose);
                if (elapsed is 2 or 15 or 120 or 240 or 320 or 365 or 390)
                    TestContext.Out.WriteLine(
                        $"trays={trayCount} seconds={elapsed} live={alive} allMobs={mobs} meat={meats} " +
                        $"meatOnGrid={meatOnGrid} fangInMeatCents={fangCents} unspentCents={liveReserveCents} issuedCents={issuedReserve.Values.Sum()} floorQuota={loose}/{metrics.Limit} partial={metrics.Partial} blocked={metrics.Blocked} " +
                        $"meatFreshness={meatWithFreshness} meatRotting={meatWithRotting} unhealthyPlants={damagedEnvironment}");

                if (elapsed == 2)
                {
                    Assert.That(firstCohort.Count, Is.EqualTo(trayCount * 2),
                        "The first cohort must come from the usual scheduled, mature auto-harvest.");
                    Assert.That(firstCohort.All(uid => issuedReserve.TryGetValue(uid, out var cents) && cents > 0),
                        Is.True, "Each actual harvested source must issue a positive rare reserve.");
                    if (offGrid)
                    {
                        // Model a grown mob wandering beyond the floor boundary.
                        // Only its position changes, not damage, genetics or contents.
                        var wandered = firstCohort.First();
                        e.System<SharedTransformSystem>().SetCoordinates(wandered,
                            new EntityCoordinates(map.MapUid, new Vector2(-5f, -5f)));
                        Assert.That(e.GetComponent<TransformComponent>(wandered).GridUid, Is.Null);
                    }
                }
                if (elapsed == 390)
                {
                    Assert.That(firstCohort.All(uid => !e.EntityExists(uid) || e.IsQueuedForDeletion(uid)), Is.True,
                        "The first cohort must destruct by ordinary passive damage, without manual attack or deletion.");
                    Assert.That(meats, Is.GreaterThanOrEqualTo(firstCohort.Count),
                        "The first passively destructed cohort must yield actual meat entities.");
                    Assert.That(fangCents, Is.GreaterThanOrEqualTo(firstCohort.Sum(uid => issuedReserve[uid])),
                        "The whole first cohort's actual issued reserve must reach meat.");
                    if (offGrid)
                        Assert.That(meats - meatOnGrid, Is.GreaterThan(0),
                            "A real off-grid source must leave actual meat outside the original floor.");
                    Assert.That(loose, Is.Zero, "This diagnostic records the current exclusion of mobs and meat from the grown item quota.");
                    TestContext.Out.WriteLine(
                        $"peak trays={trayCount} alive={peakAlive} allMobs={peakMobs} meat={peakMeat} quota={peakLoose} " +
                        $"partial={metrics.Partial} blocked={metrics.Blocked}");
                }
            });
        }

        // A destructive pool instance is discarded; its test clock never
        // returns to a normal reusable instance.
        await pair.CleanReturnAsync();
    }
}
