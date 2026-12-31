using System;
using System.Linq;
using System.Numerics;
using Content.Server.Gravity;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.CombatMode;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class ChemistryInteractionTests
{
    [TestCase("CryostasisBeaker", 20)]
    [TestCase("Beaker", 0)]
    public async Task BeakerLandingAfterPneumaticShot(string prototype, int remaining)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var origin = map.GridCoords.Offset(new Vector2(0.5f, 0.5f));
        EntityUid user = default, gun = default, beaker = default;
        await pair.Server.WaitAssertion(() =>
        {
            for (var x = 1; x <= 8; x++)
                entities.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(x, 0), map.Tile.Tile);
            entities.System<GravitySystem>().EnableGravity(map.Grid);
            user = entities.SpawnEntity("MobHuman", origin);
            entities.System<SharedCombatModeSystem>().SetInCombatMode(user, true);
            gun = entities.SpawnEntity("WeaponImprovisedPneumaticCannon", origin);
            Assert.That(entities.System<SharedHandsSystem>().TryPickup(user, gun), Is.True);
            var tank = entities.SpawnEntity("OxygenTankFilled", origin);
            Assert.That(entities.System<ItemSlotsSystem>().TryInsert(gun, "gas_tank", tank, null), Is.True);
            beaker = entities.SpawnEntity(prototype, origin);
            var solutions = entities.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(beaker, "beaker", out var source, out _), Is.True);
            Assert.That(solutions.TryAddReagent(source.Value, "Water", 20), Is.True);
            var containers = entities.System<SharedContainerSystem>();
            Assert.That(containers.Insert(beaker, containers.GetContainer(gun, "storagebase")), Is.True);
        });
        await pair.RunSeconds(2);
        await pair.Server.WaitAssertion(() =>
        {
            entities.System<GunSystem>().AttemptShoot(user, gun, entities.GetComponent<GunComponent>(gun),
                origin.Offset(new Vector2(4, 0)));
            Assert.That(entities.HasComponent<ThrownItemComponent>(beaker), Is.True);
        });
        await pair.RunSeconds(1);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entities.HasComponent<ThrownItemComponent>(beaker), Is.False);
            Assert.That(entities.System<SharedSolutionContainerSystem>().GetTotalPrototypeQuantity(beaker, "Water"),
                Is.EqualTo(FixedPoint2.New(remaining)));
            entities.DeleteEntity(beaker);
            entities.DeleteEntity(gun);
            entities.DeleteEntity(user);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("Hypospray", false, false)]
    [TestCase("Hypospray", true, false)]
    [TestCase("Hypopen", false, false)]
    [TestCase("HypoMini", false, true)]
    public async Task InjectingAnotherMobRequiresTwoSeconds(string prototype, bool melee, bool drop)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var solutions = entities.System<SharedSolutionContainerSystem>();
        EntityUid user = default, target = default, hypo = default;
        await pair.Server.WaitAssertion(() =>
        {
            user = entities.SpawnEntity("MobHuman", map.GridCoords);
            target = entities.SpawnEntity("MobHuman", map.GridCoords);
            hypo = entities.SpawnEntity(prototype, map.GridCoords);
            Assert.That(entities.System<SharedHandsSystem>().TryPickup(user, hypo), Is.True);
            Assert.That(solutions.TryGetSolution(hypo, "hypospray", out var source, out _), Is.True);
            Assert.That(solutions.TryAddReagent(source.Value, "Bicaridine", 10), Is.True);

            if (melee)
                entities.EventBus.RaiseLocalEvent(hypo, new MeleeHitEvent([target], user, hypo, new DamageSpecifier(), null));
            else
                entities.System<SharedInteractionSystem>().UserInteraction(user, map.GridCoords, target);

            var action = entities.GetComponent<DoAfterComponent>(user).DoAfters.Values.Single();
            Assert.That(action.Args.Event, Is.TypeOf<HyposprayDoAfterEvent>());
            Assert.That(action.Args.Delay, Is.EqualTo(TimeSpan.FromSeconds(2)));
        });

        await pair.RunTicksSync(pair.Server.Timing.TickRate);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(solutions.GetTotalPrototypeQuantity(hypo, "Bicaridine"), Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(solutions.GetTotalPrototypeQuantity(target, "Bicaridine"), Is.EqualTo(FixedPoint2.Zero));
            if (drop)
                Assert.That(entities.System<SharedHandsSystem>().TryDrop(user, hypo), Is.True);
        });

        await pair.RunTicksSync(pair.Server.Timing.TickRate + 2);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(solutions.GetTotalPrototypeQuantity(hypo, "Bicaridine"), Is.EqualTo(FixedPoint2.New(drop ? 10 : 5)));
            Assert.That(solutions.GetTotalPrototypeQuantity(target, "Bicaridine").Float(), drop ? Is.Zero : Is.Positive);
            entities.DeleteEntity(hypo);
            entities.DeleteEntity(user);
            entities.DeleteEntity(target);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SelfInjectionAndEmergencyMedipenRemainImmediate()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var solutions = entities.System<SharedSolutionContainerSystem>();
            var hands = entities.System<SharedHandsSystem>();
            var interaction = entities.System<SharedInteractionSystem>();
            var user = entities.SpawnEntity("MobHuman", map.GridCoords);
            var hypo = entities.SpawnEntity("Hypospray", map.GridCoords);
            Assert.That(hands.TryPickup(user, hypo), Is.True);
            Assert.That(solutions.TryGetSolution(hypo, "hypospray", out var source, out _), Is.True);
            Assert.That(solutions.TryAddReagent(source.Value, "Bicaridine", 5), Is.True);
            interaction.UserInteraction(user, map.GridCoords, hypo);
            Assert.That(solutions.GetTotalPrototypeQuantity(user, "Bicaridine"), Is.EqualTo(FixedPoint2.New(5)));
            Assert.That(hands.TryDrop(user, hypo), Is.True);

            var target = entities.SpawnEntity("MobHuman", map.GridCoords);
            var pen = entities.SpawnEntity("EmergencyMedipen", map.GridCoords);
            Assert.That(hands.TryPickup(user, pen), Is.True);
            interaction.UserInteraction(user, map.GridCoords, target);
            Assert.That(solutions.GetTotalPrototypeQuantity(target, "Epinephrine"), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(entities.GetComponent<DoAfterComponent>(user).DoAfters, Is.Empty);
            entities.DeleteEntity(pen);
            entities.DeleteEntity(hypo);
            entities.DeleteEntity(user);
            entities.DeleteEntity(target);
        });
        await pair.CleanReturnAsync();
    }
}
