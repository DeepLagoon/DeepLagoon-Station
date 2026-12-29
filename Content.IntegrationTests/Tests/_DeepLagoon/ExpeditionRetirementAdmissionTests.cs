using System;
using System.Numerics;
using Content.Server._DeepLagoon.Performance;
using Content.Server.Mind;
using Content.Server.Salvage;
using Content.Server.Salvage.Expeditions;
using Content.Server.Shuttles.Events;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared.Salvage;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

#pragma warning disable RA0002 // Seed a legacy flight admitted before dispatch retirement.
[TestFixture, NonParallelizable]
public sealed class ExpeditionRetirementAdmissionTests
{
    [Test]
    public async Task InterruptedFirstFlightsRetirePausedMapsOneAtATime()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var home = await pair.CreateTestMap();
        var targets = new EntityUid[12];
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var timing = pair.Server.ResolveDependency<IGameTiming>();
            var maps = em.System<SharedMapSystem>();
            var salvage = em.System<SalvageSystem>();
            var deletion = em.System<StagedMapDeletionSystem>();
            for (var i = 0; i < targets.Length; i++)
            {
                var target = targets[i] = maps.CreateMap(out var id, runMapInit: true);
                em.EnsureComponent<MapGridComponent>(target);
                var mission = em.AddComponent<SalvageExpeditionComponent>(target);
                mission.MissionParams = new SalvageMissionParams { Index = (ushort) i, MissionType = SalvageMissionType.Elimination };
                maps.SetPaused(id, true);
                mission.AwaitFirstLanding(timing.CurTime);
                Assert.That(mission.DispatchExpiresAt, Is.EqualTo(timing.CurTime + TimeSpan.FromMinutes(10)));
                em.SpawnEntity(null, new EntityCoordinates(target, Vector2.Zero));
            }

            salvage.Update(0);
            Assert.That(deletion.PendingCount, Is.Zero);
            foreach (var target in targets)
                em.GetComponent<SalvageExpeditionComponent>(target).DispatchExpiresAt = timing.CurTime;

            salvage.Update(0);
            Assert.That(deletion.PendingCount, Is.EqualTo(1));
        });

        await pair.Server.WaitRunTicks(90);
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            foreach (var target in targets)
                Assert.That(em.EntityExists(target), Is.False);
            Assert.That(em.EntityExists(home.Grid), Is.True);
            Assert.That(em.System<StagedMapDeletionSystem>().PendingCount, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AnIncomingOrLandedCrewKeepsItsDirectExpedition()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var home = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var now = pair.Server.ResolveDependency<IGameTiming>().CurTime;
            var target = em.System<SharedMapSystem>().CreateMap(out _, runMapInit: true);
            em.EnsureComponent<MapGridComponent>(target);
            var mission = em.AddComponent<SalvageExpeditionComponent>(target);
            mission.MissionParams = new SalvageMissionParams { Index = 1, MissionType = SalvageMissionType.Elimination };
            mission.EndTime = now + TimeSpan.FromMinutes(37);
            mission.AwaitFirstLanding(now - TimeSpan.FromMinutes(11));
            var deletion = em.System<StagedMapDeletionSystem>();
            em.EnsureComponent<ShuttleComponent>(home.Grid);
            var flight = em.AddComponent<FTLComponent>(home.Grid);
            flight.State = FTLState.Travelling;
            flight.TargetCoordinates = new EntityCoordinates(target, Vector2.Zero);
            em.System<SalvageSystem>().Update(0);
            Assert.That(deletion.IsPending(target), Is.False);
            Assert.That(mission.DispatchExpiresAt, Is.GreaterThan(now));
            Assert.That(em.GetComponent<MetaDataComponent>(target).EntityPaused, Is.False);
            em.RemoveComponent<FTLComponent>(home.Grid);
            var landed = new FTLCompletedEvent(home.Grid, target);
            em.EventBus.RaiseLocalEvent(home.Grid.Owner, ref landed, true);
            Assert.That(mission.DispatchExpiresAt, Is.Null);
            Assert.That(mission.EndTime, Is.EqualTo(now + TimeSpan.FromMinutes(37)));
            Assert.That(mission.Stage, Is.EqualTo(ExpeditionStage.Running));
            em.System<SalvageSystem>().Update(0);
            Assert.That(deletion.IsPending(target), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CachedDestinationCannotStartFlightToRetiringMap(bool dock)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var home = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var target = maps.CreateMap(out _);
            em.EnsureComponent<MapGridComponent>(target); // Native expedition surfaces are both maps and grids.
            var destination = em.AddComponent<FTLDestinationComponent>(target);
            destination.Enabled = true;
            var beacon = em.SpawnEntity(null, new EntityCoordinates(target, Vector2.Zero));
            var shuttle = em.EnsureComponent<ShuttleComponent>(home.Grid);
            em.System<StagedMapDeletionSystem>().Queue(target);
            Assert.That(destination.Enabled, Is.False);
            // Reproduce a cached/programmatic request even if another publisher re-enabled it.
            destination.Enabled = true;
            if (dock) em.System<ShuttleSystem>().FTLToDock(home.Grid, shuttle, beacon);
            else em.System<ShuttleSystem>().FTLToCoordinates(home.Grid, shuttle, new EntityCoordinates(target, Vector2.Zero), Angle.Zero);
            Assert.That(em.HasComponent<FTLComponent>(home.Grid), Is.False);
            Assert.That(em.GetComponent<TransformComponent>(home.Grid).MapUid, Is.EqualTo(home.MapUid));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ExpiredDispatchRetirementIsCancelledForArrivedOrInboundCrew(bool inbound)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var home = await pair.CreateTestMap();
        EntityUid target = default, body = default;
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            target = em.System<SharedMapSystem>().CreateMap(out _);
            em.EnsureComponent<MapGridComponent>(target);
            var mission = em.AddComponent<SalvageExpeditionComponent>(target);
            mission.MissionParams = new SalvageMissionParams { Index = 1, MissionType = SalvageMissionType.Elimination };
            mission.DispatchExpiresAt = pair.Server.ResolveDependency<IGameTiming>().CurTime - TimeSpan.FromSeconds(1);
            mission.Stage = ExpeditionStage.Added;
            var destination = em.AddComponent<FTLDestinationComponent>(target);
            destination.Enabled = true;
            var deletion = em.System<StagedMapDeletionSystem>();
            deletion.Queue(target);
            if (inbound)
            {
                em.EnsureComponent<ShuttleComponent>(home.Grid);
                var flight = em.AddComponent<FTLComponent>(home.Grid);
                flight.State = FTLState.Travelling;
                flight.TargetCoordinates = new EntityCoordinates(target, Vector2.Zero);
            }
            else
            {
                // Simulate the legacy race: arrival clears the expiry after deletion was queued.
                body = em.SpawnEntity("MobHuman", new EntityCoordinates(target, Vector2.Zero));
                var minds = em.System<MindSystem>();
                minds.TransferTo(minds.CreateMind(null, "Arrived explorer"), body);
                mission.DispatchExpiresAt = null;
                mission.Stage = ExpeditionStage.Running;
            }
            deletion.Update(0);
            Assert.That(deletion.IsPending(target), Is.False);
            Assert.That(deletion.PendingCount, Is.Zero);
            Assert.That(em.EntityExists(target), Is.True);
            if (inbound)
            {
                Assert.That(mission.DispatchExpiresAt, Is.GreaterThan(pair.Server.ResolveDependency<IGameTiming>().CurTime));
                em.RemoveComponent<FTLComponent>(home.Grid);
            }
            else
            {
                Assert.That(em.EntityExists(body), Is.True);
                Assert.That(em.GetComponent<MetaDataComponent>(target).EntityPaused, Is.False);
                Assert.That(destination.Enabled, Is.True);
            }
        });
        await pair.CleanReturnAsync();
    }
}
