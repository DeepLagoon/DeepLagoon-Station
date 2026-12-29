using System;
using System.Collections;
using System.Linq;
using System.Numerics;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Cleanup;
using Content.Server._DeepLagoon.Performance;
using Content.Server._NF.Bank;
using Content.Shared.GameTicking;
using GameTiming = Robust.Shared.Timing.GameTiming;
using IGameTiming = Robust.Shared.Timing.IGameTiming;
using Content.Server._DeepLagoon.SpaceChunks;
using Content.Shared._DeepLagoon.SpaceEnvironment;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

public sealed partial class SpaceChunkPersistenceTests
{
    [Test]
    public async Task RepeatedFlushClearsDeferredAndPriorityRetirementsWithoutDroppingLiveRoots()
    {
        await using var pair = await StartHarness();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var deletion = em.System<StagedMapDeletionSystem>();
            var budget = em.System<AdaptiveLoadSystem>().BackgroundWork;
            var age = em.System<AgeCleanupSystem>();

            void CleanupTick()
            {
                budget.Begin(true, .125, 70);
                var granted = deletion.GrantedBudgetMs;
                deletion.Update(0);
                Assert.That(deletion.GrantedBudgetMs - granted, Is.EqualTo(4).Within(.001));
            }

            try
            {
                for (var round = 0; round < 3; round++)
                {
                    var protectedMap = maps.CreateMap(out _);
                    var protectedBody = em.SpawnAttachedTo(null, new EntityCoordinates(protectedMap, Vector2.Zero));
                    em.AddComponent<BankCharacterComponent>(protectedBody).User = Guid.NewGuid();
                    deletion.Queue(protectedMap);
                    CleanupTick();
                    Assert.That(deletion.DeferredCount, Is.EqualTo(1));
                    deletion.Prioritize(protectedMap);
                    CleanupTick();
                    Assert.That(deletion.GetQueueMetrics()[(int)RetirementClass.Arrival].Deferred, Is.EqualTo(1));

                    em.EventBus.RaiseEvent(EventSource.Local, new RoundRestartCleanupEvent());
                    Assert.That(em.EntityExists(protectedBody), Is.True);
                    Assert.That(deletion.IsPending(protectedMap), Is.True,
                        "Other round-end handlers may still need the old retirement and cargo state.");

                    // Model a loader that queues a final cancelled job during
                    // teardown, after the round notification but before flush.
                    var late = maps.CreateMap(out _, runMapInit: false);
                    em.AddComponent<AgeCleanupComponent>(em.SpawnAttachedTo(null, new EntityCoordinates(late, Vector2.Zero)));
                    deletion.Queue(late);
                    deletion.Prioritize(late);
                    Assert.That(age.ScheduledCount, Is.Positive);
                    var periodic = em.System<Content.Server._Mono.Cleanup.GridCleanupSystem>();
                    for (var i = 0; i < 32; i++)
                        maps.CreateGridEntity(em.GetComponent<MapComponent>(late).MapId);
                    Assert.That(periodic.CandidateCapacity, Is.GreaterThanOrEqualTo(32));
                    em.FlushEntities();
                    Assert.That(periodic.CandidateCapacity, Is.Zero);
                    Assert.That(deletion.PendingCount, Is.Zero);
                    Assert.That(deletion.DeferredCount, Is.Zero);
                    Assert.That(deletion.CargoInTransit, Is.Zero);
                    Assert.That(age.ScheduledCount, Is.Zero);
                    Assert.That(age.TrackedCount, Is.Zero);
                    Assert.That(deletion.GetQueueMetrics().All(q => q.Pending == 0 && q.Deferred == 0), Is.True);

                    var fresh = maps.CreateMap(out _, runMapInit: false);
                    deletion.Queue(fresh);
                    CleanupTick();
                    Assert.That(em.EntityExists(fresh), Is.False);
                    if (deletion.IsPending(fresh)) CleanupTick();
                    Assert.That(deletion.PendingCount, Is.Zero);
                }
            }
            finally
            {
                budget.Begin(false, 1, 0);
            }
        });
    }

    [Test]
    public async Task DeletingAMapUnlinksEveryAgeCheckImmediatelyIncludingTheCurrentPassTail()
    {
        await using var pair = await StartHarness();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var age = em.System<AgeCleanupSystem>();
            var clock = (GameTiming)pair.Server.ResolveDependency<IGameTiming>();
            var original = clock.TimeBase;
            try
            {
                var kept = maps.CreateMap(out _, runMapInit: false);
                var survivor = em.SpawnAttachedTo(null, new EntityCoordinates(kept, Vector2.Zero));
                em.AddComponent<AgeCleanupComponent>(survivor);
                for (var cycle = 1; cycle <= 4; cycle++)
                {
                    var old = maps.CreateMap(out _, runMapInit: false);
                    for (var i = 0; i < 384; i++)
                        em.AddComponent<AgeCleanupComponent>(em.SpawnAttachedTo(null, new EntityCoordinates(old, Vector2.Zero)));
                    Assert.That(age.ScheduledCount, Is.EqualTo(385));
                    clock.TimeBase = (original.Item1 + TimeSpan.FromSeconds(11 * cycle), original.Item2);
                    age.Update(0); // At most 128 checks, so the original tail is still queued.
                    em.DeleteEntity(old);
                    Assert.That(age.ScheduledCount, Is.EqualTo(1));
                    Assert.That(age.TrackedCount, Is.EqualTo(1));
                    Assert.That(em.EntityExists(survivor), Is.True);
                }
                em.DeleteEntity(kept);
                Assert.That(age.ScheduledCount, Is.Zero);
            }
            finally
            {
                clock.TimeBase = original;
            }
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RetirementRechecksChildrenReplacedInADeletionCallback(bool protectNewChild)
    {
        await using var pair = await StartHarness();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var transform = em.System<SharedTransformSystem>();
            var deletion = em.System<StagedMapDeletionSystem>();
            var clock = (GameTiming)pair.Server.ResolveDependency<IGameTiming>();
            var original = clock.TimeBase;
            var kept = maps.CreateMap(out _);
            var safe = new EntityCoordinates(kept, Vector2.Zero);
            var children = Enumerable.Range(0, 40)
                .Select(_ => em.SpawnAttachedTo(null, map.GridCoords))
                .ToArray();
            var added = EntityUid.Invalid;
            var moved = EntityUid.Invalid;
            var removed = 0;
            void OnDeleted(Entity<MetaDataComponent> entity)
            {
                if (!children.Contains(entity.Owner) || ++removed != 10)
                    return;

                // Removing a second sibling and adding a new one leaves exactly
                // the expected child count, but changes the live enumeration.
                moved = children.First(uid => uid != entity.Owner && em.EntityExists(uid));
                transform.SetCoordinates(moved, safe);
                added = em.SpawnAttachedTo(null, map.GridCoords);
                if (protectNewChild)
                    em.AddComponent<BankCharacterComponent>(added).User = Guid.NewGuid();
            }

            try
            {
                em.EntityDeleted += OnDeleted;
                deletion.Queue(map.MapUid);
                for (var i = 0; i < 128 && deletion.PendingCount != 0 && deletion.DeferredCount == 0; i++)
                    deletion.Update(0);
                Assert.That(added.IsValid(), Is.True);
                Assert.That(em.EntityExists(moved), Is.True);
                Assert.That(em.EntityExists(added), Is.EqualTo(protectNewChild));
                Assert.That(deletion.DeferredCount, Is.EqualTo(protectNewChild ? 1 : 0));
                if (protectNewChild)
                {
                    Assert.That(em.EntityExists(map.Grid.Owner), Is.True);
                    transform.SetCoordinates(added, safe);
                    clock.TimeBase = (original.Item1 + TimeSpan.FromSeconds(2), original.Item2);
                }

                DrainPriorityTestQueue(deletion);
                Assert.That(em.EntityExists(map.Grid.Owner), Is.False);
                Assert.That(removed, Is.EqualTo(children.Length - 1));
                Assert.That(em.EntityExists(moved), Is.True);
                Assert.That(em.EntityExists(added), Is.EqualTo(protectNewChild));
            }
            finally
            {
                em.EntityDeleted -= OnDeleted;
                clock.TimeBase = original;
                em.DeleteEntity(kept);
            }
        });
    }

    [Test]
    public async Task OnlyEmptySpaceStagesCanShareAFinalizationSlice()
    {
        await using var pair = await StartHarness();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var deletion = em.System<StagedMapDeletionSystem>();
            deletion.Update(0);
            Assert.That(deletion.PendingCount, Is.Zero);

            EntityUid Stage()
            {
                var uid = maps.CreateMap(out _, runMapInit: false);
                deletion.QueueSpaceStagingMap(uid);
                return uid;
            }

            var stages = Enumerable.Range(0, 9).Select(_ => Stage()).ToArray();
            var ordinary = maps.CreateMap(out _, runMapInit: false);
            deletion.Queue(ordinary);
            var last = Stage();
            // A new protected descendant invalidates the empty-stage assumption.
            var cargo = em.SpawnEntity(null, new EntityCoordinates(last, Vector2.Zero));
            em.AddComponent<Content.Server._NF.Bank.BankCharacterComponent>(cargo);
            var remaining = stages.Length;
            var batched = false;
            for (var i = 0; i < 20 && remaining > 0; i++)
            {
                deletion.Update(0);
                var next = stages.Count(uid => em.EntityExists(uid));
                Assert.That(remaining - next, Is.LessThanOrEqualTo(StagedMapDeletionSystem.MaxEmptyStagesPerUpdate));
                batched |= remaining - next > 1;
                remaining = next;
                Assert.That(em.EntityExists(ordinary), Is.True);
            }
            Assert.That(remaining, Is.Zero);
            Assert.That(batched, Is.True);
            for (var i = 0; i < 5; i++) deletion.Update(0);
            Assert.That(em.EntityExists(ordinary), Is.False);
            Assert.That(em.EntityExists(last) && em.EntityExists(cargo), Is.True);
            Assert.That(deletion.IsPending(last), Is.True);
            em.DeleteEntity(cargo);
        });
        // Let the deferred request retry before the native server is reused.
        await Pump(pair, () => pair.Server.EntMan.System<StagedMapDeletionSystem>().PendingCount == 0,
            limit: 240, pollTicks: 5);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task GrantedButExpiredDeletionSliceStillRetiresOneBranch(bool cargo)
    {
        await using var pair = await StartHarness();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var deletion = em.System<StagedMapDeletionSystem>();
            // The native harness is reused across cases. Remove the completed
            // queue entry from the preceding case before seeding this one.
            deletion.Update(0);
            Assert.That(deletion.PendingCount, Is.Zero);
            var branch = cargo ? em.SpawnEntity(null, map.GridCoords) : map.Grid.Owner;
            deletion.Queue(map.Grid);
            var background = em.System<AdaptiveLoadSystem>().BackgroundWork;
            var timestamp = typeof(AdaptiveWorkBudget).GetField("_timestamp", Private)!;
            var enabled = typeof(AdaptiveWorkBudget).GetField("_enabled", Private)!;
            var previousTimestamp = timestamp.GetValue(background);
            var previousEnabled = enabled.GetValue(background);
            try
            {
                // A granted progress slice can expire between Acquire and the first
                // loop condition (GC, scheduling or the preceding setup). Reproduce
                // that deterministically without making the test sleep or race.
                timestamp.SetValue(background, (Func<long>)(() => Stopwatch.GetTimestamp() - Stopwatch.Frequency));
                enabled.SetValue(background, false);
                deletion.Update(0);
                Assert.That(em.EntityExists(branch), Is.False,
                    "A granted cleanup slice must complete at least one branch, even if its deadline has elapsed.");
                Assert.That(em.EntityExists(map.MapUid), Is.True);
                if (cargo)
                    Assert.That(em.EntityExists(map.Grid), Is.True,
                        "An expired slice must not turn into unbounded recursive grid deletion.");
            }
            finally
            {
                timestamp.SetValue(background, previousTimestamp);
                enabled.SetValue(background, previousEnabled);
                deletion.Update(0);
            }
        });
    }

    [Test]
    public async Task RequiredRetirementRunsBeforeUnrelatedDeletionBacklog()
    {
        await using var pair = await StartHarness();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var deletion = em.System<StagedMapDeletionSystem>();
            deletion.Update(0);
            Assert.That(deletion.PendingCount, Is.Zero);
            for (var i = 0; i < 32; i++) em.SpawnEntity(null, map.GridCoords);
            var required = em.System<SharedMapSystem>().CreateGridEntity(map.MapId);
            em.System<SharedMapSystem>().SetTile(required, Vector2i.Zero, map.Tile.Tile);
            deletion.Queue(map.Grid);
            deletion.Queue(required);
            deletion.Prioritize(required);
            deletion.Prioritize(required); // Repeated readiness checks must not duplicate work.
            deletion.Update(0);
            Assert.That(em.EntityExists(required), Is.False);
            Assert.That(em.EntityExists(map.Grid), Is.True);
            Assert.That(em.GetComponent<TransformComponent>(map.Grid).ChildCount, Is.EqualTo(32));
        });
    }

    [Test]
    public async Task BlockedArrivalLoadsBeforePreviouslyQueuedRadarRegions()
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid distant = default;
        await pair.Server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            var grid = maps.CreateGridEntity(map.MapId);
            maps.SetTile(grid, Vector2i.Zero, map.Tile.Tile);
            distant = grid.Owner;
            em.System<SharedTransformSystem>().SetCoordinates(distant, new EntityCoordinates(map.MapUid, new Vector2(3000, 0)));
            em.System<MetaDataSystem>().SetEntityName(map.Grid, "DL-normal-priority-hull");
            em.System<MetaDataSystem>().SetEntityName(distant, "DL-urgent-priority-hull");
            em.EnsureComponent<SpaceEnvironmentComponent>(map.MapUid);
            ExpireIdle(em);
        });
        await Pump(pair, () => !em.EntityExists(map.Grid) && !em.EntityExists(distant) &&
            em.System<SpaceChunkSystem>().SleepingRegions == 2 &&
            typeof(SpaceChunkSystem).GetField("_work", Private)!.GetValue(em.System<SpaceChunkSystem>()) == null);
        await pair.Server.WaitAssertion(() =>
        {
            var chunks = em.System<SpaceChunkSystem>();
            var cold = (IDictionary)typeof(SpaceChunkSystem).GetField("_cold", Private)!.GetValue(chunks)!;
            var urgent = cold.Values.Cast<object>().Single(region =>
                ((Box2)region.GetType().GetField("Bounds")!.GetValue(region)!).Center.X > 1000);
            var ordinary = cold.Values.Cast<object>().Single(region => !ReferenceEquals(region, urgent));
            var request = typeof(SpaceChunkSystem).GetMethod("RequestRegion", Private)!;
            foreach (var region in new[] { ordinary, urgent })
                request.Invoke(chunks, new[] { region.GetType().GetField("Id")!.GetValue(region), (object)false });
            Assert.That(chunks.PrepareArrival(new EntityCoordinates(map.MapUid, new Vector2(3000, 0)), 64), Is.False);
            Assert.That((bool)typeof(SpaceChunkSystem).GetMethod("StartRequestedLoad", Private)!.Invoke(chunks, null)!, Is.True);
            var load = typeof(SpaceChunkSystem).GetField("_load", Private)!.GetValue(chunks)!;
            Assert.That(load.GetType().GetField("Region")!.GetValue(load), Is.SameAs(urgent));
        });
        await Pump(pair, () => em.System<SpaceChunkSystem>().SleepingRegions == 0);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.EntityExists(Named(em, "DL-normal-priority-hull")), Is.True);
            Assert.That(em.EntityExists(Named(em, "DL-urgent-priority-hull")), Is.True);
        });
        await Finish(pair, disk);
    }
}
