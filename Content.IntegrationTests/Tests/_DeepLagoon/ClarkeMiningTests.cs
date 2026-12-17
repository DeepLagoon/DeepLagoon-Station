using System;
using System.Collections.Generic;
using Content.Server.Gatherable;
using Content.Server.Mech.Equipment.EntitySystems;
using Content.Server.Mech.Systems;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class ClarkeMiningTests
{
    [TestCase("WeaponMechMeleeDrill", false, 2, 24)]
    [TestCase("WeaponMechMeleeDrill", true, 3, 24)]
    [TestCase("WeaponMechMeleeDrillDiamond", false, 3, 12)]
    [TestCase("WeaponMechMeleeDrillDiamond", true, 5, 12)]
    public async Task ClarkeDrillMinesTheSelectedPattern(string drillPrototype, bool wide, int count, int cost)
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
            Assert.That(em.GetComponent<MechClarkeDrillControlComponent>(uid).WideAction, Is.Not.Null);
            mech.CurrentSelectedEquipment = drill;

            var first = Rock(1, 0);
            var second = Rock(2, 0);
            var third = Rock(3, 0);
            var sideA = Rock(1, -1);
            var sideB = Rock(1, 1);
            var sideC = Rock(1, -2);
            var sideD = Rock(1, 2);
            var rocks = new[] { first, second, third, sideA, sideB, sideC, sideD };

            foreach (var rock in rocks)
                Assert.That(gatherable.CanGatherWith(rock, drill), Is.True);

            var energy = mech.Energy;
            var evt = new MechClarkeDrillEvent { Performer = pilot, Target = first, Wide = wide };
            em.EventBus.RaiseLocalEvent(uid, evt);
            Assert.That(evt.Handled, Is.True);
            Assert.That((energy - mech.Energy).Float(), Is.EqualTo(count * cost));
            Assert.That(gatherable.CanGatherWith(first, drill), Is.False);
            Assert.That(gatherable.CanGatherWith(second, drill), Is.EqualTo(wide));
            Assert.That(gatherable.CanGatherWith(third, drill), Is.EqualTo(wide || count == 2));
            foreach (var side in new[] { sideA, sideB })
                Assert.That(gatherable.CanGatherWith(side, drill), Is.EqualTo(!wide));
            foreach (var side in new[] { sideC, sideD })
                Assert.That(gatherable.CanGatherWith(side, drill), Is.EqualTo(!wide || count == 3));

            EntityUid Rock(int x, int y) =>
                em.SpawnEntity("AsteroidRock", new EntityCoordinates(grid, x + 0.5f, y + 0.5f));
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
