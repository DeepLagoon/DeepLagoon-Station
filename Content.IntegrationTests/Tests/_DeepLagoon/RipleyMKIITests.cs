using System.Linq;
using Content.Server.Mech.Components;
using Content.Server.Mech.Systems;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Charges.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Content.Shared.Mech.Equipment.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.RCD;
using Content.Shared.RCD.Components;
using Content.Shared.Repairable;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class RipleyMKIITests
{
    [Test]
    public async Task SeatedPilotCanOpenButCannotKeepAnUnselectedMountedRcdWindow()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = true });
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        var mechs = em.System<MechSystem>();
        EntityUid chassis = default, rcd = default, pilot = default;
        await pair.Server.WaitAssertion(() =>
        {
            chassis = em.SpawnEntity("MechRipley2Battery", map.GridCoords);
            rcd = em.SpawnEntity("MechEquipmentRipleyMKIIRCD", map.GridCoords);
            pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), pilot);
            mechs.InsertEquipment(chassis, rcd);
            Assert.That(mechs.TryInsert(chassis, pilot), Is.True);
            var mech = em.GetComponent<MechComponent>(chassis);
            mech.CurrentSelectedEquipment = rcd;
            em.Dirty(chassis, mech);
        });
        await pair.RunTicksSync(10);
        await pair.Server.WaitAssertion(() =>
        {
            em.EventBus.RaiseLocalEvent(chassis, new MechEngineeringConfigureRcdEvent { Performer = pilot });
            var ui = em.System<SharedUserInterfaceSystem>();
            Assert.That(ui.IsUiOpen(rcd, RcdUiKey.Key, pilot), Is.True);
            var mech = em.GetComponent<MechComponent>(chassis);
            mech.CurrentSelectedEquipment = null;
            em.Dirty(chassis, mech);
        });
        await pair.RunTicksSync(20);
        await pair.Server.WaitAssertion(() =>
            Assert.That(em.System<SharedUserInterfaceSystem>().IsUiOpen(rcd, RcdUiKey.Key, pilot), Is.False));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LooseEngineeringClampCannotStartARepair()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var user = em.SpawnEntity("MobHuman", map.GridCoords);
            var tool = em.SpawnEntity("MechEquipmentRipleyEngineeringClamp", map.GridCoords);
            Assert.That(em.System<SharedHandsSystem>().TryPickupAnyHand(user, tool, animate: false), Is.True);
            var repair = new DoAfterArgs(em, user, 1f, new RepairFinishedEvent(), user, used: tool)
            {
                NeedHand = true,
            };
            Assert.That(em.System<SharedDoAfterSystem>().TryStartDoAfter(repair), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task UsingAClampOnTheChassisInstallsItInsteadOfStoringIt()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        EntityUid uid = default, clamp = default;
        await server.WaitAssertion(() =>
        {
            uid = em.SpawnEntity("MechRipley2Battery", map.GridCoords);
            var pilot = em.SpawnEntity("MobHuman", map.GridCoords.Offset(new System.Numerics.Vector2(1f, 0f)));
            clamp = em.SpawnEntity("MechEquipmentRipleyEngineeringClamp", map.GridCoords);
            em.GetComponent<MechEquipmentComponent>(clamp).InstallDuration = 0.05f;
            Assert.That(em.System<SharedHandsSystem>().TryPickupAnyHand(pilot, clamp, animate: false), Is.True);
            em.System<SharedInteractionSystem>().InteractUsing(pilot, clamp, uid, map.GridCoords);
        });

        await server.WaitRunTicks(30);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<MechComponent>(uid).EquipmentContainer.Contains(clamp), Is.True);
            Assert.That(em.GetComponent<StorageComponent>(uid).Container.Contains(clamp), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SeatedPilotTowsWithMkIIAndEjectionReleasesTheLoad()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var mech = em.SpawnEntity("MechRipley2Battery", map.GridCoords);
            var pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            var crate = em.SpawnEntity("CrateGenericSteel", map.GridCoords.Offset(new System.Numerics.Vector2(1f, 0f)));
            var pull = em.System<PullingSystem>();
            var mechs = em.System<MechSystem>();

            Assert.That(mechs.TryInsert(mech, pilot), Is.True);
            Assert.That(pull.TryGetControlledPuller(pilot, out var controlled), Is.True);
            Assert.That(controlled, Is.EqualTo(mech));
            Assert.That(pull.TryStartPull(controlled, crate), Is.True);
            Assert.That(em.GetComponent<PullableComponent>(crate).Puller, Is.EqualTo(mech));

            Assert.That(mechs.TryEject(mech), Is.True);
            Assert.That(em.GetComponent<PullableComponent>(crate).Puller, Is.Null);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RepairChassisHasFourSlotsAndRoutesMatchingCartridges()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        await server.WaitAssertion(() =>
        {
            var mechs = em.System<MechSystem>();
            var storageSystem = em.System<SharedStorageSystem>();
            var charges = em.System<SharedChargesSystem>();
            var supply = em.System<RipleyMKIIStorageSystem>();

            var uid = em.SpawnEntity("MechRipley2Battery", map.GridCoords);
            var mk1 = em.SpawnEntity("MechRipleyBattery", map.GridCoords);
            var mech = em.GetComponent<MechComponent>(uid);
            Assert.That(mech.Airtight, Is.True);
            Assert.That(em.GetComponent<MechAirComponent>(uid).Air.Pressure, Is.GreaterThan(0));
            Assert.That(mech.MaxEquipmentAmount, Is.EqualTo(4));

            var rcd = em.SpawnEntity("MechEquipmentRipleyMKIIRCD", map.GridCoords);
            var srk = em.SpawnEntity("MechEquipmentRipleyMKIISRK", map.GridCoords);
            var engineer = em.SpawnEntity("MechEquipmentRipleyEngineeringClamp", map.GridCoords);
            var grabber = em.SpawnEntity("MechEquipmentGrabber", map.GridCoords);
            mechs.InsertEquipment(mk1, rcd);
            Assert.That(em.GetComponent<MechComponent>(mk1).EquipmentContainer.Contains(rcd), Is.False);
            foreach (var tool in new[] { rcd, srk, engineer, grabber })
                mechs.InsertEquipment(uid, tool);
            Assert.That(mech.EquipmentContainer.ContainedEntities.Count, Is.EqualTo(4));
            var tools = em.System<SharedMechEngineeringToolsSystem>();
            Assert.That(tools.TryGetRcdForSwipe(uid, out var swipable), Is.True);
            Assert.That(swipable, Is.EqualTo(rcd));

            var pilot = em.SpawnEntity("MobHuman", map.GridCoords);
            Assert.That(mechs.TryInsert(uid, pilot), Is.True);
            mech.CurrentSelectedEquipment = rcd;
            Assert.That(tools.TryGetMountedPreviewTool<RCDComponent>(pilot, out var previewOrigin, out var previewTool, out _), Is.True);
            Assert.That(previewOrigin, Is.EqualTo(uid));
            Assert.That(previewTool, Is.EqualTo(rcd));
            Assert.That(tools.TryGetMountedPreviewTool<ShipRepairToolComponent>(pilot, out _, out _, out _), Is.False);
            mech.CurrentSelectedEquipment = srk;
            Assert.That(tools.TryGetMountedPreviewTool<RCDComponent>(pilot, out _, out _, out _), Is.False);
            Assert.That(tools.TryGetMountedPreviewTool<ShipRepairToolComponent>(pilot, out _, out previewTool, out _), Is.True);
            Assert.That(previewTool, Is.EqualTo(srk));
            mech.CurrentSelectedEquipment = rcd;
            var power = mech.Energy;
            Assert.That(tools.TryUsePower(rcd, mk1, 2, null, pay: true), Is.False);
            Assert.That(mech.Energy, Is.EqualTo(power));
            Assert.That(tools.TryUsePower(rcd, uid, 2, null, pay: true), Is.True);
            Assert.That((power - mech.Energy).Float(), Is.EqualTo(48f).Within(0.01f));

            var rcdAmmo = em.SpawnEntity("RCDAmmo", map.GridCoords);
            var srkAmmo = em.SpawnEntity("ShipRepairDeviceAmmo", map.GridCoords);
            var unrelated = em.SpawnEntity("SteelOre1", map.GridCoords);
            Assert.That(storageSystem.Insert(uid, unrelated, out _), Is.False);
            Assert.That(storageSystem.Insert(uid, srkAmmo, out _), Is.True);
            var missing = charges.GetMissingCharges(rcd);
            Assert.That(missing, Is.GreaterThan(0));
            Assert.That(supply.TryRefillTool(uid, rcd), Is.False);
            Assert.That(charges.GetMissingCharges(rcd), Is.EqualTo(missing));

            Assert.That(storageSystem.Insert(uid, rcdAmmo, out _), Is.True);
            Assert.That(supply.TryRefillTool(uid, rcd), Is.True);
            Assert.That(charges.GetMissingCharges(rcd), Is.Zero);
            Assert.That(em.GetComponent<StorageComponent>(uid).Container.Contains(rcdAmmo), Is.True);

            var repairMissing = charges.GetMissingCharges(srk);
            Assert.That(supply.TryRefillTool(uid, srk), Is.True);
            Assert.That(charges.GetMissingCharges(srk), Is.EqualTo(repairMissing - 100));
        });
        await pair.CleanReturnAsync();
    }
}
