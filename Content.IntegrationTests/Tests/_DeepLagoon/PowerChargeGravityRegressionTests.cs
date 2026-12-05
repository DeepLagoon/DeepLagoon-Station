using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Gravity;
using Content.Server.Shuttles.Components;
using Content.Shared.Gravity;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class PowerChargeGravityRegressionTests
{
    [Test]
    public async Task PowerChargeBoundedTransitionReproduction()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected=false, Destructive=true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var transforms = em.System<SharedTransformSystem>();
            var physics = em.System<SharedPhysicsSystem>();
            var chargeSystem = em.System<PowerChargeSystem>();
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.PerformanceLogLevel, 1);
            var caseIndex = 0;
            foreach (var (prototype, tiles, items) in new[]
                { ("StationAnchor", 16, 0), ("StationAnchor", 512, 0), ("GravityGenerator", 1, 2048) })
            {
                var preparation = Stopwatch.GetTimestamp();
                var grid = maps.CreateGridEntity(map.MapId);
                transforms.SetCoordinates(grid.Owner, new EntityCoordinates(map.MapUid, new Vector2(++caseIndex * 200, 200)));
                em.EnsureComponent<ShuttleComponent>(grid.Owner);
                var floor = new List<(Vector2i, Tile)>();
                for (var n = 0; n < tiles; n++) floor.Add((new Vector2i((n % 32) * 2, (n / 32) * 2), map.Tile.Tile));
                maps.SetTiles(grid, floor);
                for (var n = 0; n < items; n++)
                {
                    var item = em.SpawnEntity(null, new EntityCoordinates(grid.Owner, new Vector2(.5f)));
                    var body = em.AddComponent<PhysicsComponent>(item);
                    physics.SetBodyType(item, BodyType.Dynamic, body: body);
                    em.AddComponent<GravityAffectedComponent>(item);
                }
                var device = em.SpawnEntity(prototype, new EntityCoordinates(grid.Owner, new Vector2(.5f)));
                var charge = em.GetComponent<PowerChargeComponent>(device);
                void Set(string property, object value) => typeof(PowerChargeComponent).GetProperty(property)!.SetValue(charge, value);
                Set(nameof(PowerChargeComponent.ChargeRate), 1f);
                em.GetComponent<ApcPowerReceiverComponent>(device).Powered = true;
                var maximum = 0.0;
                for (var cycle = 0; cycle < 3; cycle++)
                {
                    Set(nameof(PowerChargeComponent.Active), false);
                    Set(nameof(PowerChargeComponent.SwitchedOn), true);
                    Set(nameof(PowerChargeComponent.Charge), .9f);
                    chargeSystem.Update(.2f);
                    var on = chargeSystem.LastDiagnostics!.Slowest;
                    Set(nameof(PowerChargeComponent.SwitchedOn), false);
                    Set(nameof(PowerChargeComponent.Charge), .1f);
                    chargeSystem.Update(.2f);
                    var off = chargeSystem.LastDiagnostics!.Slowest;
                    maximum = Math.Max(maximum, Math.Max(on.TotalMs, off.TotalMs));
                    Assert.That(chargeSystem.LastDiagnostics.SlowestEntity, Is.EqualTo(device));
                    TestContext.Out.WriteLine($"PowerCharge repro: prototype={prototype}; tiles={tiles}; items={items}; cycle={cycle}; " +
                        $"on_ms={on.TotalMs:F3}; on_transition_ms={on.TransitionMs:F3}; " +
                        $"off_ms={off.TotalMs:F3}; off_transition_ms={off.TransitionMs:F3}; gc_ms={chargeSystem.LastDiagnostics.GcPauseMs:F3}");
                }
                TestContext.Out.WriteLine($"PowerCharge repro preparation: prototype={prototype}; total_ms={Stopwatch.GetElapsedTime(preparation).TotalMilliseconds:F1}; max_update_ms={maximum:F3}");
                // Leave the small fixture in the isolated test map, but do not update it in later cases.
                Set(nameof(PowerChargeComponent.Intact), false);
            }
            // A simultaneous outage exercises RefreshGravity once per generator.
            // Lightweight entities retain the real charging and gravity handlers.
            foreach (var count in new[] { 32, 256, 1024, 4096, 8192 })
            {
                var preparation = Stopwatch.GetTimestamp();
                var grid = maps.CreateGridEntity(map.MapId);
                transforms.SetCoordinates(grid.Owner, new EntityCoordinates(map.MapUid, new Vector2(++caseIndex * 200, 200)));
                maps.SetTile(grid, Vector2i.Zero, map.Tile.Tile);
                var devices = new List<PowerChargeComponent>();
                for (var n = 0; n < count; n++)
                {
                    var uid = em.SpawnEntity(null, new EntityCoordinates(grid.Owner, new Vector2(.5f)));
                    em.AddComponent<AppearanceComponent>(uid);
                    em.AddComponent<ApcPowerReceiverComponent>(uid);
                    var charge = em.AddComponent<PowerChargeComponent>(uid);
                    void Set(string property, object value) => typeof(PowerChargeComponent).GetProperty(property)!.SetValue(charge, value);
                    Set(nameof(PowerChargeComponent.Active), true);
                    Set(nameof(PowerChargeComponent.SwitchedOn), false);
                    Set(nameof(PowerChargeComponent.Charge), .1f);
                    Set(nameof(PowerChargeComponent.ChargeRate), 1f);
                    em.AddComponent<GravityGeneratorComponent>(uid);
                    devices.Add(charge);
                }
                var preparedMs = Stopwatch.GetElapsedTime(preparation).TotalMilliseconds;
                chargeSystem.Update(.2f);
                var diagnostic = chargeSystem.LastDiagnostics!;
                Assert.That(diagnostic.Devices, Is.EqualTo(count));
                Assert.That(devices.All(charge => !charge.Active), Is.True);
                TestContext.Out.WriteLine($"PowerCharge simultaneous outage: count={count}; preparation_ms={preparedMs:F1}; " +
                    $"total_ms={diagnostic.TotalMs:F3}; transition_ms={diagnostic.Totals.TransitionMs:F3}; gc_ms={diagnostic.GcPauseMs:F3}");
                foreach (var charge in devices)
                    typeof(PowerChargeComponent).GetProperty(nameof(PowerChargeComponent.Intact))!.SetValue(charge, false);
                if (diagnostic.TotalMs > 2000) break;
            }
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.PerformanceLogLevel, 0);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GravityActivationUpdatesNestedItemsWithoutTouchingOtherGrids()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected=false, Destructive=true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var transforms = em.System<SharedTransformSystem>();
            var physics = em.System<SharedPhysicsSystem>();
            var other = maps.CreateGridEntity(map.MapId);
            maps.SetTile(other, Vector2i.Zero, map.Tile.Tile);
            transforms.SetCoordinates(other.Owner, new EntityCoordinates(map.MapUid, new Vector2(100, 100)));
            EntityUid Body(EntityUid parent)
            {
                var uid = em.SpawnEntity(null, new EntityCoordinates(parent, Vector2.Zero));
                var body = em.AddComponent<PhysicsComponent>(uid);
                physics.SetBodyType(uid, BodyType.Dynamic, body: body);
                em.AddComponent<GravityAffectedComponent>(uid).Weightless = true;
                return uid;
            }
            var direct = Body(map.Grid.Owner);
            var nested = Body(direct);
            var unrelated = Body(other.Owner);
            em.GetComponent<GravityComponent>(map.Grid.Owner).Enabled = false;
            em.GetComponent<GravityComponent>(other.Owner).Enabled = true;
            // Deliberately stale: the event for another grid must not refresh this.
            em.GetComponent<GravityAffectedComponent>(unrelated).Weightless = true;
            Assert.That(em.GetComponent<TransformComponent>(unrelated).GridUid, Is.EqualTo(other.Owner));
            var generator = em.SpawnEntity("GravityGenerator", map.GridCoords);
            var charge = em.GetComponent<PowerChargeComponent>(generator);
            void SetCharge(string property, object value) => typeof(PowerChargeComponent).GetProperty(property)!.SetValue(charge, value);
            SetCharge(nameof(PowerChargeComponent.Active), false);
            SetCharge(nameof(PowerChargeComponent.Charge), .9f);
            SetCharge(nameof(PowerChargeComponent.ChargeRate), 1f);
            em.GetComponent<ApcPowerReceiverComponent>(generator).Powered = true;
            var chargeSystem = em.System<PowerChargeSystem>();
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.PerformanceLogLevel, 1);
            chargeSystem.Update(.2f);
            Assert.That(chargeSystem.LastDiagnostics, Is.Not.Null);
            Assert.That(chargeSystem.LastDiagnostics!.Devices, Is.EqualTo(1));
            Assert.That(chargeSystem.LastDiagnostics.SlowestEntity, Is.EqualTo(generator));
            Assert.That(chargeSystem.LastDiagnostics.Slowest.TransitionMs, Is.GreaterThan(0));
            Assert.That(em.GetComponent<GravityAffectedComponent>(direct).Weightless, Is.False);
            Assert.That(em.GetComponent<GravityAffectedComponent>(nested).Weightless, Is.False);
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.PerformanceLogLevel, 0);
            chargeSystem.Update(0);
            Assert.That(chargeSystem.LastDiagnostics, Is.Null, "Disabled diagnostics must release the previous sample.");
            Assert.That(em.GetComponent<GravityAffectedComponent>(unrelated).Weightless, Is.True);
            SetCharge(nameof(PowerChargeComponent.SwitchedOn), false);
            SetCharge(nameof(PowerChargeComponent.Charge), .1f);
            chargeSystem.Update(.2f);
            Assert.That(em.GetComponent<GravityAffectedComponent>(direct).Weightless, Is.True);
            Assert.That(em.GetComponent<GravityAffectedComponent>(nested).Weightless, Is.True);
            transforms.SetCoordinates(nested, new EntityCoordinates(other.Owner, Vector2.Zero));
            Assert.That(em.GetComponent<GravityAffectedComponent>(nested).Weightless, Is.False);

            // Multiple generators share a grid. Losing one must not disable the other.
            var backup = em.SpawnEntity("GravityGenerator", map.GridCoords);
            var backupCharge = em.GetComponent<PowerChargeComponent>(backup);
            void SetBackup(string property, object value) => typeof(PowerChargeComponent).GetProperty(property)!.SetValue(backupCharge, value);
            SetCharge(nameof(PowerChargeComponent.SwitchedOn), true);
            SetCharge(nameof(PowerChargeComponent.Charge), .9f);
            SetBackup(nameof(PowerChargeComponent.ChargeRate), 1f);
            SetBackup(nameof(PowerChargeComponent.Active), false);
            SetBackup(nameof(PowerChargeComponent.Charge), .9f);
            em.GetComponent<ApcPowerReceiverComponent>(backup).Powered = true;
            chargeSystem.Update(.2f);
            SetCharge(nameof(PowerChargeComponent.SwitchedOn), false);
            SetCharge(nameof(PowerChargeComponent.Charge), .1f);
            chargeSystem.Update(.2f);
            Assert.That(em.GetComponent<GravityAffectedComponent>(direct).Weightless, Is.False);
            em.DeleteEntity(backup);
            Assert.That(em.GetComponent<GravityAffectedComponent>(direct).Weightless, Is.True,
                "Deleting the last active generator must remove its indexed membership.");

            SetCharge(nameof(PowerChargeComponent.SwitchedOn), true);
            SetCharge(nameof(PowerChargeComponent.Charge), .9f);
            chargeSystem.Update(.2f);
            transforms.SetCoordinates(generator, new EntityCoordinates(other.Owner, Vector2.Zero));
            var gravity = em.System<GravitySystem>();
            gravity.RefreshGravity(other.Owner);
            Assert.That(em.GetComponent<GravityAffectedComponent>(direct).Weightless, Is.True,
                "Moving an active generator must refresh its previous grid.");
            em.RemoveComponent<GravityGeneratorComponent>(generator);
            Assert.That(em.GetComponent<GravityComponent>(other.Owner).Enabled, Is.False,
                "Removing the generator component must release the last membership on its new grid.");
        });
        await pair.CleanReturnAsync();
    }
}
