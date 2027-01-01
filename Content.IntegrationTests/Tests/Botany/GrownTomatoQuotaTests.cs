using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Examine;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Localization;
using Robust.Shared.Utility;
using Robust.Shared.Serialization.Markdown.Mapping;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture, NonParallelizable]
public sealed class GrownTomatoQuotaTests
{
    private const string Quota = "botany.grown_killer_tomato_limit";

    private static EntityUid Plant(IEntityManager entities, EntityCoordinates coordinates, int amount = 2)
    {
        var tray = entities.SpawnEntity("hydroponicsTray", coordinates);
        var plant = entities.SpawnEntity("KillerTomatoPlants", coordinates);
        entities.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
        var holder = entities.GetComponent<PlantHolderComponent>(plant);
        holder.Age = 20;
        holder.LastHarvest = 20;
        holder.ReadyForHarvest = true;
        entities.System<PlantSystem>().AdjustYield(plant, amount - 2);
        return plant;
    }

    private static void Auto(IEntityManager entities, EntityUid plant)
    {
        var grow = new PlantGrowEvent(entities.GetComponent<TransformComponent>(plant).ParentUid);
        entities.EventBus.RaiseLocalEvent(plant, ref grow);
    }

    private static EntityUid[] Grown(IEntityManager e) => e.EntityQuery<ProduceComponent>(true)
        .Where(p => p.PlantProtoId?.Id == "KillerTomatoPlants" && p.PlantData != null &&
            e.GetComponent<MetaDataComponent>(p.Owner).EntityPrototype?.ID == "MobTomatoKiller" &&
            !e.IsQueuedForDeletion(p.Owner))
        .Select(p => p.Owner).ToArray();

    [Test]
    public async Task DefaultQuotaBoundsOversizedBatchWithoutConsumingItemSlots()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            config.SetCVar(HarvestCVars.GridLimit, 0);
            var plant = Plant(e, map.GridCoords, 82);
            Auto(e, plant);
            Assert.That(Grown(e), Has.Length.EqualTo(80),
                "A regular crop cannot issue the 81st outstanding grown killer tomato.");
            Assert.That(e.GetComponent<PendingHarvestComponent>(plant).Products, Has.Count.EqualTo(2));
            Assert.That(e.GetComponent<PlantHolderComponent>(plant).ReadyForHarvest, Is.True);
            Assert.That(e.System<HarvestLimitSystem>().LooseOnGrid(map.Grid.Owner), Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OutstandingMobsRetainOriginSlotUntilDestroyedAndFrozenAutoBatchResumes()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            Assert.That(config.IsCVarRegistered(Quota), Is.True);
            config.SetCVar(Quota, 3);
            config.SetCVar(HarvestCVars.GridLimit, 0);

            // A plain NPC of the very same prototype is not a botanical harvest.
            var plain = e.SpawnEntity("MobTomatoKiller", map.GridCoords);
            var first = Plant(e, map.GridCoords);
            Auto(e, first);
            Assert.That(Grown(e), Has.Length.EqualTo(2));
            Assert.That(e.GetComponent<PlantHolderComponent>(first).ReadyForHarvest, Is.False);
            var earlier = Grown(e).ToHashSet();
            var waiting = Plant(e, map.GridCoords);
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(3));
            var partial = Grown(e).Single(uid => !earlier.Contains(uid));
            var fang = e.GetComponent<RareHarvestReserveComponent>(partial).Cents;
            Assert.That(fang, Is.Positive);
            var pending = e.GetComponent<PendingHarvestComponent>(waiting);
            Assert.That(pending.Products, Has.Count.EqualTo(1));
            e.System<PlantSystem>().AdjustPotency(waiting, 40);

            var maps = e.System<SharedMapSystem>();
            var transform = e.System<SharedTransformSystem>();
            var anotherGrid = maps.CreateGridEntity(map.MapId);
            transform.SetWorldPosition(anotherGrid, new Vector2(30, 0));
            maps.SetTile(anotherGrid, Vector2i.Zero, map.Tile.Tile);
            var moved = earlier.First();
            var otherCoords = new EntityCoordinates(anotherGrid.Owner, new Vector2(0.5f));
            transform.SetCoordinates(moved, otherCoords);
            var crate = e.SpawnEntity("CrateGeneric", otherCoords);
            var containers = e.System<SharedContainerSystem>();
            var pocket = containers.EnsureContainer<Container>(crate, "tomato-quota-fixture");
            Assert.That(containers.Insert(moved, pocket), Is.True);
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(3), "Carrying a living tomato away must not free its origin slot.");
            Assert.That(e.GetComponent<PendingHarvestComponent>(waiting), Is.SameAs(pending));

            Assert.That(containers.Remove(moved, pocket), Is.True);
            transform.SetCoordinates(moved, new EntityCoordinates(map.MapUid, new Vector2(100, 100)));
            Assert.That(e.GetComponent<TransformComponent>(moved).GridUid, Is.Null);
            e.System<MobStateSystem>().ChangeMobState(moved, MobState.Dead);
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(3), "A corpse in open space still occupies the original quota.");

            config.SetCVar(Quota, 1);
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(3), "Lowering a limit never deletes existing NPCs.");
            Assert.That(e.EntityExists(plain), Is.True);
            config.SetCVar(Quota, 3);
            e.DeleteEntity(moved);
            var beforeRetry = Grown(e).ToHashSet();
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(3), "Exactly one destroyed entity frees exactly one slot.");
            var resumed = Grown(e).Single(uid => !beforeRetry.Contains(uid));
            Assert.That(e.GetComponent<RareHarvestReserveComponent>(resumed).Cents, Is.EqualTo(fang),
                "The pending crop must keep its original chemistry even if the source genotype changes.");
            Assert.That(e.HasComponent<PendingHarvestComponent>(waiting), Is.False);
            Assert.That(e.GetComponent<PlantHolderComponent>(waiting).ReadyForHarvest, Is.False);
            Assert.That(e.System<HarvestLimitSystem>().LooseOnGrid(map.Grid.Owner), Is.Zero);

            // Independent farm on another grid has an independent budget.
            var secondFarm = Plant(e, otherCoords);
            Auto(e, secondFarm);
            Assert.That(Grown(e), Has.Length.EqualTo(5));
            Assert.That(e.System<HarvestLimitSystem>().LooseOnGrid(anotherGrid.Owner), Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ExamineExplainsOnlyCurrentlyBlockedTomatoCropWithoutRoutineCounter()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            config.SetCVar(Quota, 1);
            var limits = e.System<HarvestLimitSystem>();
            var user = e.SpawnAttachedTo("MobHuman", map.GridCoords);
            var advice = Loc.GetString("botany-grown-tomato-examine");
            Assert.That(advice, Is.EqualTo("Урожай ждёт: разделайте томаты-убийцы.")
                .Or.EqualTo("Harvest waiting: butcher the killer tomatoes."));
            string Examine(EntityUid target)
            {
                var args = new ExaminedEvent(new FormattedMessage(), target, user, true, true);
                e.EventBus.RaiseLocalEvent(target, args);
                return args.GetTotalMessage().ToString();
            }
            void Check(EntityUid plant, bool blocked)
            {
                foreach (var entity in new[] { plant, e.GetComponent<TransformComponent>(plant).ParentUid })
                {
                    var message = Examine(entity);
                    Assert.That(message.Contains(advice), Is.EqualTo(blocked));
                    Assert.That(message, Does.Not.Contain("Выращенных здесь томатов-убийц")
                        .And.Not.Contain("Grown killer tomatoes originating here"));
                }
            }

            var first = Plant(e, map.GridCoords, 1);
            Check(first, false);
            Auto(e, first);
            Assert.That(limits.OutstandingTomatoes(map.Grid.Owner), Is.EqualTo(1));
            // Other plants at a full quota do not warn before their own batch is blocked.
            var waiting = Plant(e, map.GridCoords, 1);
            Check(first, false);
            Check(waiting, false);
            Auto(e, waiting);
            Assert.That(e.GetComponent<PendingHarvestComponent>(waiting).Products, Has.Count.EqualTo(1));
            Check(waiting, true);
            var mob = Grown(e).Single();
            e.System<MobStateSystem>().ChangeMobState(mob, MobState.Dead);
            Assert.That(limits.OutstandingTomatoes(map.Grid.Owner), Is.EqualTo(1));
            Check(waiting, true);

            // Capacity returns before the next automatic retry: no stale warning.
            e.DeleteEntity(mob);
            Assert.That(limits.OutstandingTomatoes(map.Grid.Owner), Is.Zero);
            Assert.That(e.HasComponent<PendingHarvestComponent>(waiting), Is.True);
            Check(waiting, false);
            Auto(e, waiting);
            Assert.That(e.HasComponent<PendingHarvestComponent>(waiting), Is.False);
            Assert.That(limits.OutstandingTomatoes(map.Grid.Owner), Is.EqualTo(1));
            Check(waiting, false);

            // The independent ordinary loose-item quota and existing inspect text remain.
            var ordinaryTray = e.SpawnAttachedTo("hydroponicsTray", map.GridCoords);
            var ordinary = e.SpawnAttachedTo("TomatoPlants", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(ordinaryTray, ordinary);
            var ordinaryMessage = Loc.GetString("botany-grid-harvest-examine", ("count", 0), ("limit", limits.Limit), ("remaining", 0));
            foreach (var target in new[] { ordinaryTray, ordinary })
            {
                var message = Examine(target);
                Assert.That(message, Does.Contain(ordinaryMessage));
                Assert.That(message, Does.Not.Contain(advice));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SplitOriginKeepsOneQuotaForBothHullFragments()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            Assert.That(config.IsCVarRegistered(Quota), Is.True);
            config.SetCVar(Quota, 2);
            var original = Plant(e, map.GridCoords);
            Auto(e, original);
            Assert.That(Grown(e), Has.Length.EqualTo(2));

            // Native post-split dispatch: one original hull has spawned a new fragment.
            var maps = e.System<SharedMapSystem>();
            var part = maps.CreateGridEntity(map.MapId);
            e.System<SharedTransformSystem>().SetWorldPosition(part, new Vector2(30, 0));
            maps.SetTile(part, Vector2i.Zero, map.Tile.Tile);
            var split = new GridSplitEvent(new[] { part.Owner }, map.Grid.Owner);
            e.EventBus.RaiseLocalEvent(map.Grid.Owner, ref split, true);

            var waiting = Plant(e, new EntityCoordinates(part.Owner, new Vector2(0.5f)));
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(2), "A hull fragment should not acquire a second quota by splitting.");
            Assert.That(e.GetComponent<PendingHarvestComponent>(waiting).Products, Has.Count.EqualTo(2));
            e.DeleteEntity(Grown(e).First());
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(2));
            Assert.That(e.GetComponent<PendingHarvestComponent>(waiting).Products, Has.Count.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }

    // Ordinary map saves intentionally omit MapSavable=false NPCs. Real runtime
    // world snapshots explicitly serialize approved entities, including these mobs.
    // Include only this hull, its descendants and its map root; the other hull is
    // never captured, even if it is in the same live map.
    private static MappingDataNode RuntimeGridSnapshot(IEntityManager e, EntityUid grid)
    {
        var map = e.GetComponent<TransformComponent>(grid).MapUid!.Value;
        var graph = new HashSet<EntityUid> { map };
        var stack = new Stack<EntityUid>();
        stack.Push(grid);
        while (stack.TryPop(out var uid))
        {
            if (!graph.Add(uid))
                continue;
            using var children = e.GetComponent<TransformComponent>(uid).ChildEnumerator;
            while (children.MoveNext(out var child))
                stack.Push(child);
        }

        var serializer = new EntitySerializer(e.EntitySysManager.DependencyCollection, new SerializationOptions
        {
            Category = FileCategory.Save,
            MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
            RejectExternalReferences = true
        });
        serializer.OnIsSerializeable += (Entity<MetaDataComponent> entity, ref bool allowed) => allowed &= graph.Contains(entity.Owner);
        serializer.ReserveYamlIds(graph);
        foreach (var uid in graph)
        {
            if (e.GetComponent<MetaDataComponent>(uid).EntityPrototype is { MapSavable: false })
                serializer.SerializeRuntimeEntity(uid, graph);
            else
                serializer.SerializeEntity(uid);
        }
        Assert.That(serializer.ErroringEntities, Is.Empty);
        Assert.That(serializer.EntityData.Count, Is.EqualTo(graph.Count));
        return serializer.Write();
    }

    [Test]
    public async Task SeparateGridSavesPreserveOriginAcrossDeletionAndReload()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var config = pair.Server.ResolveDependency<IConfigurationManager>();
            Assert.That(config.IsCVarRegistered(Quota), Is.True);
            config.SetCVar(Quota, 2);
            config.SetCVar(HarvestCVars.GridLimit, 0);
            var maps = e.System<SharedMapSystem>();
            var loader = e.System<MapLoaderSystem>();
            var other = maps.CreateGridEntity(map.MapId);
            var transform = e.System<SharedTransformSystem>();
            transform.SetWorldPosition(other, new Vector2(30, 0));
            maps.SetTile(other, Vector2i.Zero, map.Tile.Tile);

            var plant = Plant(e, map.GridCoords);
            Auto(e, plant);
            Assert.That(Grown(e), Has.Length.EqualTo(2));
            var moved = Grown(e).First();
            transform.SetCoordinates(moved, new EntityCoordinates(other.Owner, new Vector2(0.5f)));

            // Existing map exports deliberately exclude all ordinary NPCs.
            Assert.That(e.GetComponent<MetaDataComponent>(moved).EntityPrototype!.MapSavable, Is.False);
            // Capture the closed runtime graphs independently, with external references rejected.
            var sourceSave = RuntimeGridSnapshot(e, map.Grid.Owner);
            var awaySave = RuntimeGridSnapshot(e, other.Owner);

            e.DeleteEntity(map.Grid.Owner);
            Assert.That(Grown(e), Is.EquivalentTo(new[] { moved }));
            Assert.That(loader.TryLoadGeneric(sourceSave, "tomato origin runtime reload", out var restored,
                new MapLoadOptions { ExpectedCategory = FileCategory.Save }), Is.True);
            var restoredGrid = restored!.Grids.Single().Owner;
            Assert.That(Grown(e), Has.Length.EqualTo(2));
            var waiting = Plant(e, new EntityCoordinates(restoredGrid, new Vector2(0.5f)));
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(2), "The surviving away tomato still belongs to the restored source.");
            Assert.That(e.GetComponent<PendingHarvestComponent>(waiting).Products, Has.Count.EqualTo(2));

            e.DeleteEntity(other.Owner);
            Assert.That(loader.TryLoadGeneric(awaySave, "tomato away runtime reload", out var awayRestored,
                new MapLoadOptions { ExpectedCategory = FileCategory.Save }), Is.True);
            Assert.That(Grown(e), Has.Length.EqualTo(2));
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(2), "Reloading the away tomato must not silently rebind it to its destination.");
            var restoredAway = Grown(e).Single(uid => e.GetComponent<TransformComponent>(uid).GridUid == awayRestored!.Grids.Single().Owner);
            e.DeleteEntity(restoredAway);
            Auto(e, waiting);
            Assert.That(Grown(e), Has.Length.EqualTo(2));
            Assert.That(e.GetComponent<PendingHarvestComponent>(waiting).Products, Has.Count.EqualTo(1));
            Assert.That(e.System<HarvestLimitSystem>().LooseOnGrid(restoredGrid), Is.Zero);
        });
        await pair.CleanReturnAsync();
    }
}
