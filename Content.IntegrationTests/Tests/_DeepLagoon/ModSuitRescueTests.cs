using System.Numerics;
using Content.Server._DeepLagoon.Modsuits;
using Content.Shared._Goobstation.Clothing.Components;
using Content.Shared._Goobstation.Clothing.Systems;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class ModSuitRescueTests
{
    [TestCase(MobState.Alive, false)]
    [TestCase(MobState.Critical, true)]
    [TestCase(MobState.Dead, true)]
    public async Task RescuerCanOnlyOpenAndRetractAnIncapacitatedPatientsSuit(MobState state, bool allowed)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid patient = default, rescuer = default, suit = default;
        await pair.Server.WaitAssertion(() =>
        {
            patient = em.SpawnEntity("MobHuman", map.GridCoords);
            rescuer = em.SpawnEntity("MobHuman", map.GridCoords);
            // The empty test map has no atmosphere; keep the rescuer healthy while waiting.
            em.System<Content.Server.Damage.Systems.GodmodeSystem>().EnableGodmode(rescuer);
            suit = em.SpawnEntity("ClothingModsuitStandartPowerCell", map.GridCoords);
            var inventory = em.System<InventorySystem>();
            Assert.That(inventory.TryEquip(patient, suit, "back", silent: true, force: true), Is.True);
            var toggle = em.GetComponent<ToggleableClothingComponent>(suit);
            var deployment = em.System<ToggleableClothingSystem>();
            foreach (var part in toggle.ClothingUids.Keys)
                Assert.That(deployment.SetPartDeployed(patient, (suit, toggle), part, true), Is.True);
            Assert.That(em.System<SharedSealableClothingSystem>().TryStartSealToggleProcess((suit, em.GetComponent<SealableClothingControlComponent>(suit)), patient), Is.True);
        });
        await pair.RunTicksSync(600);
        await pair.Server.WaitAssertion(() =>
        {
            em.System<MobStateSystem>().ChangeMobState(patient, state);
            var seal = em.GetComponent<SealableClothingControlComponent>(suit);
            Assert.That(seal.IsCurrentlySealed, Is.True);
            var attempt = new ClothingSealAttemptEvent(rescuer);
            em.EventBus.RaiseLocalEvent(suit, attempt);
            Assert.That(attempt.Cancelled, Is.EqualTo(!allowed));
            var mods = em.System<ModSystem>();
            Assert.That(mods.TryRetractForRescue(suit, rescuer), Is.False, "An active suit must be opened first");
            Assert.That(em.System<SharedSealableClothingSystem>().TryStartSealToggleProcess((suit, seal), rescuer), Is.EqualTo(allowed));
        });
        await pair.RunTicksSync(600);
        await pair.Server.WaitAssertion(() =>
        {
            var mods = em.System<ModSystem>();
            var deployment = em.System<ToggleableClothingSystem>();
            var inventory = em.System<InventorySystem>();
            Assert.That(em.GetComponent<SealableClothingControlComponent>(suit).IsCurrentlySealed, Is.EqualTo(!allowed));
            var transforms = em.System<SharedTransformSystem>();
            transforms.SetCoordinates(rescuer, map.GridCoords.Offset(new Vector2(50, 0)));
            Assert.That(mods.TryRetractForRescue(suit, rescuer), Is.False, "A remote rescuer cannot retract the suit");
            transforms.SetCoordinates(rescuer, em.GetComponent<TransformComponent>(patient).Coordinates);
            em.System<MobStateSystem>().ChangeMobState(patient, state);
            Assert.That(mods.TryRetractForRescue(suit, rescuer), Is.EqualTo(allowed),
                $"Patient state: {state}; deployed parts: {deployment.GetAttachedToggleStatus(suit)}");
            if (allowed)
            {
                Assert.That(deployment.GetAttachedToggleStatus(suit), Is.EqualTo(ToggleableClothingAttachedStatus.NoneToggled));
                Assert.That(inventory.TryUnequip(rescuer, patient, "back"), Is.True);
            }
        });
        await pair.CleanReturnAsync();
    }
}
