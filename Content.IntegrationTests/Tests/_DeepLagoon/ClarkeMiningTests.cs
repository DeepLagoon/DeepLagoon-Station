using System;
using System.Collections.Generic;
using System.Numerics;
using Content.Server.Gatherable;
using Content.Server.Mech.Equipment.EntitySystems;
using Content.Server.Mech.Systems;
using Content.Shared.Damage;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class ClarkeMiningTests
{
    [TestCase("WeaponMechMeleeDrill", false, 3, 24)]
    [TestCase("WeaponMechMeleeDrillDiamond", false, 6, 9)]
    [TestCase("WeaponMechMeleeDrillDiamond", true, 2, 9)]
    public async Task ClarkeDeepDrillingUsesNormalHits(string drillPrototype, bool gap, int count, int cost)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            var gatherable = em.System<GatherableSystem>();
            var mechs = em.System<MechSystem>();
            var grid = maps.CreateGridEntity(map.MapId);
            em.System<SharedTransformSystem>().SetCoordinates(grid, new EntityCoordinates(map.MapUid, 100, 100));
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            var tiles = new List<(Vector2i, Tile)>();
            for (var x = -1; x <= 8; x++)
            for (var y = -1; y <= 1; y++)
                tiles.Add((new Vector2i(x, y), floor));
            maps.SetTiles(grid, tiles);

            var at = new EntityCoordinates(grid, 0.5f, 0.5f);
            var uid = em.SpawnEntity("MechClarkeBattery", at);
            var pilot = em.SpawnEntity("MobHuman", at);
            var drill = em.SpawnEntity(drillPrototype, at);
            var clamp = em.SpawnEntity("MechEquipmentGrabberSmall", at);
            var largeClamp = em.SpawnEntity("MechEquipmentGrabber", at);
            var mech = em.GetComponent<MechComponent>(uid);
            Assert.That(mech.MaxEquipmentAmount, Is.EqualTo(2));
            mechs.InsertEquipment(uid, largeClamp);
            Assert.That(mech.EquipmentContainer.Contains(largeClamp), Is.False);
            mechs.InsertEquipment(uid, drill);
            mechs.InsertEquipment(uid, clamp);
            Assert.That(mech.EquipmentContainer.Contains(drill), Is.True);
            Assert.That(mech.EquipmentContainer.Contains(clamp), Is.True);
            Assert.That(mechs.TryInsert(uid, pilot), Is.True);
            var control = em.GetComponent<MechClarkeDrillControlComponent>(uid);
            Assert.That(control.ToggleAction, Is.Not.Null);
            mech.CurrentSelectedEquipment = drill;

            var row = new List<(int X, EntityUid Rock)>();
            for (var x = 1; x <= 7; x++)
            {
                if (!gap || x != 3)
                    row.Add((x, Rock(x, 0)));
            }
            var side = Rock(0, 1);
            var first = row[0].Rock;
            var energy = mech.Energy;
            Assert.That(Hit(first).Handled, Is.False, "Disabled mode must leave the ordinary melee hit alone");
            Assert.That(mech.Energy, Is.EqualTo(energy));

            var toggle = new MechClarkeDrillEvent { Performer = pilot };
            em.EventBus.RaiseLocalEvent(uid, toggle);
            Assert.That(toggle.Handled && control.Extended, Is.True);
            Assert.That(Hit(first).Handled, Is.True);
            Assert.That((energy - mech.Energy).Float(), Is.EqualTo(count * cost));
            foreach (var (x, rock) in row)
                Assert.That(gatherable.CanGatherWith(rock, drill), Is.EqualTo(x > count), $"rock at depth {x}");
            Assert.That(gatherable.CanGatherWith(side, drill), Is.True);

            var afterPass = mech.Energy;
            Assert.That(Hit(side).Handled, Is.True, "The enabled mode must respect its shared recovery");
            Assert.That(gatherable.CanGatherWith(side, drill), Is.True);
            Assert.That(mech.Energy, Is.EqualTo(afterPass));

            em.EventBus.RaiseLocalEvent(uid, new MechClarkeDrillEvent { Performer = pilot });
            Assert.That(control.Extended, Is.False);
            Assert.That(Hit(side).Handled, Is.False);

            EntityUid Rock(int x, int y) =>
                em.SpawnEntity("AsteroidRock", new EntityCoordinates(grid, x + 0.5f, y + 0.5f));

            MeleeHitEvent Hit(EntityUid rock)
            {
                var ev = new MeleeHitEvent(new List<EntityUid> { rock }, uid, drill, new DamageSpecifier(), null);
                em.EventBus.RaiseLocalEvent(drill, ev);
                return ev;
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("WeaponMechMeleeDrill", false, 6, 24, false, false)]
    [TestCase("WeaponMechMeleeDrillDiamond", false, 10, 9, false, false)]
    [TestCase("WeaponMechMeleeDrillDiamond", true, 6, 9, false, false)]
    [TestCase("WeaponMechMeleeDrillDiamond", false, 10, 9, true, false)]
    [TestCase("WeaponMechMeleeDrillDiamond", false, 1, 9, true, true)]
    public async Task ClarkeWideSwingCutsTwoRowsWithoutCrossingGaps(string drillPrototype, bool gap, int count, int cost,
        bool predictedMiss, bool partialCharge)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            var gatherable = em.System<GatherableSystem>();
            var mechs = em.System<MechSystem>();
            var grid = maps.CreateGridEntity(map.MapId);
            em.System<SharedTransformSystem>().SetCoordinates(grid, new EntityCoordinates(map.MapUid, 100, 100));
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            var tiles = new List<(Vector2i, Tile)>();
            for (var x = -1; x <= 4; x++)
            for (var y = -3; y <= 3; y++)
                tiles.Add((new Vector2i(x, y), floor));
            maps.SetTiles(grid, tiles);

            var at = new EntityCoordinates(grid, 0.5f, 0.5f);
            var uid = em.SpawnEntity("MechClarkeBattery", at);
            var pilot = em.SpawnEntity("MobHuman", at);
            var drill = em.SpawnEntity(drillPrototype, at);
            var mech = em.GetComponent<MechComponent>(uid);
            mechs.InsertEquipment(uid, drill);
            Assert.That(mechs.TryInsert(uid, pilot), Is.True);
            mech.CurrentSelectedEquipment = drill;

            var rocks = new List<(int X, int Y, EntityUid Rock)>();
            EntityUid center = default;
            for (var x = 1; x <= 3; x++)
            for (var y = -2; y <= 2; y++)
            {
                if (gap && x == 1 && y == -1)
                    continue;
                var rock = em.SpawnEntity("AsteroidRock", new EntityCoordinates(grid, x + 0.5f, y + 0.5f));
                rocks.Add((x, y, rock));
                if (x == 1 && y == 0)
                    center = rock;
            }

            if (partialCharge)
                Assert.That(mechs.TryChangeEnergy(uid, cost + 4 - mech.Energy, mech), Is.True);
            var energy = mech.Energy;
            var ordinary = Hit();
            Assert.That(ordinary.Handled, Is.False);
            Assert.That(mech.Energy, Is.EqualTo(energy));
            em.EventBus.RaiseLocalEvent(uid, new MechClarkeDrillEvent { Performer = pilot });
            var enhanced = Hit();
            Assert.That(enhanced.Handled, Is.True);
            Assert.That((energy - mech.Energy).Float(), Is.EqualTo(count * cost));

            var halfWidth = drillPrototype == "WeaponMechMeleeDrill" ? 1 : 2;
            foreach (var (x, y, rock) in rocks)
            {
                var shouldBreak = partialCharge
                    ? x == 1 && y == 0
                    : x <= 2 && Math.Abs(y) <= halfWidth && (!gap || y >= 0);
                Assert.That(gatherable.CanGatherWith(rock, drill), Is.EqualTo(!shouldBreak), $"tile {x}, {y}");
            }

            MeleeHitEvent Hit()
            {
                var hits = predictedMiss ? new List<EntityUid>() : new List<EntityUid> { center };
                var evt = new MeleeHitEvent(hits, uid, drill, new DamageSpecifier(), Vector2.UnitX * 1.5f);
                em.EventBus.RaiseLocalEvent(drill, evt);
                return evt;
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ClarkePkaOverdriveUsesChassisPowerAndLocksWhenOverheated()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var mechs = em.System<MechSystem>();
            var uid = em.SpawnEntity("MechClarkeBattery", map.GridCoords);
            var pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            var gun = em.SpawnEntity("WeaponMechIndustrialKineticAccelerator", map.GridCoords);
            var mech = em.GetComponent<MechComponent>(uid);
            var overdrive = em.GetComponent<MechClarkePkaOverdriveComponent>(gun);
            mechs.InsertEquipment(uid, gun);
            Assert.That(mech.EquipmentContainer.Contains(gun), Is.True);
            Assert.That(mechs.TryInsert(uid, pilot), Is.True);
            mech.CurrentSelectedEquipment = gun;

            var toggle = new MechClarkePkaToggleEvent { Performer = pilot };
            em.EventBus.RaiseLocalEvent(uid, toggle);
            Assert.That(toggle.Handled, Is.True);
            Assert.That(overdrive.Rapid, Is.True);

            var energy = mech.Energy;
            var paid = 0;
            // Hold time constant here to test the heat threshold independently of tick timing.
            for (var i = 0; i < 20 && overdrive.Rapid; i++)
            {
                var payment = new ClarkePkaPaymentEvent(10, 1);
                em.EventBus.RaiseLocalEvent(gun, ref payment);
                Assert.That(payment.Paid, Is.EqualTo(1));
                paid++;
            }

            Assert.That(paid, Is.EqualTo((int) MathF.Ceiling(overdrive.HeatCapacity)));
            Assert.That((energy - mech.Energy).Float(),
                Is.EqualTo(paid * 10 * overdrive.EnergyMultiplier * mech.WeaponEnergyUseMultiplier).Within(0.1));
            Assert.That(overdrive.Rapid, Is.False);
            var locked = new ClarkePkaPaymentEvent(10, 1);
            em.EventBus.RaiseLocalEvent(gun, ref locked);
            Assert.That(locked.Paid, Is.EqualTo(0));
        });
        await pair.CleanReturnAsync();
    }
}
