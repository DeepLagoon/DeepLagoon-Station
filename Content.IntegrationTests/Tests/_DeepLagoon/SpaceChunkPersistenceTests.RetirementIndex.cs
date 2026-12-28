using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Performance;
using Content.Server._NF.Bank;
using Content.Shared.Mind.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

public sealed partial class SpaceChunkPersistenceTests
{
    [Test]
    public async Task RetirementChecksNestedBranchesWithoutRebuildingTheIndexForEveryContainer()
    {
        await using var pair = await StartHarness();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var removal = em.System<StagedMapDeletionSystem>();
            const int count = 64;
            var map = maps.CreateMap(out _);
            var contents = new List<EntityUid>();
            for (var i = 0; i < count; i++)
            {
                var parent = em.SpawnAttachedTo(null, new EntityCoordinates(map, Vector2.Zero));
                contents.Add(em.SpawnAttachedTo(null, new EntityCoordinates(parent, Vector2.Zero)));
            }

            var builds = removal.IndexBuilds;
            var checks = removal.DirectSubtreeChecks;
            removal.Queue(map);
            for (var i = 0; i < 256 && em.EntityExists(map); i++)
                removal.Update(0);
            removal.Update(0);

            Assert.That(em.EntityExists(map), Is.False);
            foreach (var child in contents)
                Assert.That(em.EntityExists(child), Is.False);
            Assert.That(removal.DirectSubtreeChecks - checks, Is.EqualTo(count));
            Assert.That(removal.IndexBuilds, Is.EqualTo(builds));

            // A protected descendant on a later map must still prevent deletion.
            var occupied = maps.CreateMap(out _);
            var container = em.SpawnAttachedTo(null, new EntityCoordinates(occupied, Vector2.Zero));
            var passenger = em.SpawnAttachedTo(null, new EntityCoordinates(container, Vector2.Zero));
            em.AddComponent<BankCharacterComponent>(passenger).User = Guid.NewGuid();
            removal.Queue(occupied);
            removal.Update(0);
            Assert.That(em.EntityExists(passenger), Is.True);
            Assert.That(removal.IsPending(occupied), Is.True);
            Assert.That(removal.DeferredCount, Is.Positive);
            var safe = maps.CreateMap(out _);
            em.System<SharedTransformSystem>().SetCoordinates(passenger, new EntityCoordinates(safe, Vector2.Zero));
            var clock = (GameTiming) pair.Server.ResolveDependency<IGameTiming>();
            var original = clock.TimeBase;
            try
            {
                clock.TimeBase = (original.Item1 + TimeSpan.FromSeconds(2), original.Item2);
                DrainPriorityTestQueue(removal);
                Assert.That(em.EntityExists(occupied), Is.False);
                Assert.That(em.EntityExists(passenger), Is.True);
            }
            finally
            {
                clock.TimeBase = original;
                em.DeleteEntity(safe);
            }
        });
    }

    [Test]
    public async Task RetirementChecksLiveSlotsIncomingSubtreesAndFlightsBetweenBranches()
    {
        await using var pair = await StartHarness();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var removal = em.System<StagedMapDeletionSystem>();
            var test = typeof(StagedMapDeletionSystem).GetMethod("BranchProtected", Private)!
                .CreateDelegate<Func<EntityUid, bool>>(removal);
            var map = maps.CreateMap(out _);
            var outside = maps.CreateMap(out _);
            var at = new EntityCoordinates(map, Vector2.Zero);
            var away = new EntityCoordinates(outside, Vector2.Zero);
            var transforms = em.System<SharedTransformSystem>();
            for (var i = 0; i < 128; i++) em.SpawnEntity(null, at);
            var parent = em.SpawnEntity(null, away);
            var passenger = em.SpawnEntity(null, new EntityCoordinates(parent, Vector2.Zero));
            em.AddComponent<BankCharacterComponent>(passenger).User = Guid.NewGuid();
            // External siblings may share a negative ancestry check. A slot on
            // this map must still be indexed and its mind read live.
            for (var i = 0; i < 32; i++)
                em.AddComponent<MindContainerComponent>(em.SpawnAttachedTo(null, away));
            var slot = em.AddComponent<MindContainerComponent>(em.SpawnEntity(null, at));
            var flight = em.AddComponent<FTLComponent>(em.SpawnEntity(null, away));
            Assert.That(test(map), Is.False);
            var checks = removal.IndexedChecks;
            var builds = removal.IndexBuilds;
            var empty = maps.CreateMap(out _);
            Assert.That(test(empty), Is.False);
            Assert.That(test(map), Is.False);
            Assert.That(removal.IndexedChecks, Is.GreaterThan(checks));
            Assert.That(removal.IndexBuilds, Is.EqualTo(builds), "A small job should not evict the large map index.");
            em.DeleteEntity(empty);
            var alternate = maps.CreateMap(out _);
            for (var i = 0; i < 16; i++)
                em.SpawnAttachedTo(null, new EntityCoordinates(alternate, Vector2.Zero));
            Assert.That(test(alternate), Is.False);
            Assert.That(test(map), Is.False);
            Assert.That(removal.IndexBuilds, Is.EqualTo(builds), "A single interleaved large job should keep the index.");
            Assert.That(test(alternate), Is.False);
            Assert.That(test(alternate), Is.False);
            Assert.That(removal.IndexBuilds, Is.EqualTo(builds + 1), "Repeated work should promote the new large map.");
            Assert.That(test(map), Is.False);
            Assert.That(test(map), Is.False);
            em.DeleteEntity(alternate);
#pragma warning disable RA0002 // Deliberately simulate changes inside synchronous deletion callbacks.
            slot.Mind = passenger;
            Assert.That(test(map), Is.True);
            slot.Mind = null;
            flight.State = FTLState.Travelling;
            flight.TargetCoordinates = at;
            Assert.That(test(map), Is.True);
            flight.TargetCoordinates = away;
#pragma warning restore RA0002
            Assert.That(test(map), Is.False);
            transforms.SetCoordinates(parent, at);
            Assert.That(test(map), Is.True, "An existing offline character can arrive inside a moved container.");
            transforms.SetCoordinates(parent, away);
            Assert.That(test(map), Is.False);
            em.DeleteEntity(outside);
            em.DeleteEntity(map);
        });
    }

    [Test]
    public async Task RetirementLargeRootYieldsToFollowingWorkAndReleasesAllChildren()
    {
        await using var pair = await StartHarness();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var removal = em.System<StagedMapDeletionSystem>();
            var large = maps.CreateMap(out _);
            var small = maps.CreateMap(out _);
            var other = maps.CreateMap(out _);
            for (var i = 0; i < 1024; i++)
            {
                em.SpawnEntity(null, new EntityCoordinates(large, Vector2.Zero));
                em.AddComponent<MindContainerComponent>(em.SpawnEntity(null, new EntityCoordinates(other, Vector2.Zero)));
            }
            var test = typeof(StagedMapDeletionSystem).GetMethod("BranchProtected", Private)!
                .CreateDelegate<Func<EntityUid, bool>>(removal);
            Assert.That(test(large), Is.False);
            Assert.That(removal.IsRetirementProtected(large), Is.False);
            var timer = Stopwatch.StartNew();
            for (var i = 0; i < 128; i++)
                if (removal.IsRetirementProtected(large)) Assert.Fail("Unexpected remote protection.");
            var full = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            for (var i = 0; i < 128; i++)
                if (test(large)) Assert.Fail("Unexpected local protection.");
            TestContext.Out.WriteLine($"Retirement benchmark 128 checks, 1024 remote slots: full={full:F3} ms indexed={timer.Elapsed.TotalMilliseconds:F3} ms");
            var counters = new Dictionary<string, long>();
            void Sample()
            {
                counters.Clear();
                removal.CollectMemoryDiagnostics(counters.Add);
            }
            Sample();
            var initial = counters["retirement.pending"];
            var mapsBefore = counters["retirement.maps_pending"];
            var deletedBefore = counters["retirement.deleted_entities_total"];
            removal.Queue(large);
            removal.Queue(small);
            Sample();
            Assert.That(counters["retirement.pending"], Is.EqualTo(initial + 2));
            Assert.That(counters["retirement.maps_pending"], Is.GreaterThan(mapsBefore));
            Assert.That(counters["retirement.deleted_entities_total"], Is.EqualTo(deletedBefore));
            for (var i = 0; i < 256 && em.EntityExists(small); i++) removal.Update(0);
            Assert.That(em.EntityExists(small), Is.False);
            Assert.That(em.EntityExists(large), Is.True);
            for (var i = 0; i < 2048 && em.EntityExists(large); i++) removal.Update(0);
            Assert.That(em.EntityExists(large), Is.False);
            removal.Update(0);
            Sample();
            Assert.That(counters["retirement.deleted_entities_total"] - deletedBefore, Is.GreaterThanOrEqualTo(1026));
            Assert.That(counters["retirement.maps_pending"], Is.EqualTo(mapsBefore));
            em.DeleteEntity(other);
        });
    }
}
