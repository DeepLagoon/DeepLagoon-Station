using System.Collections.Generic;
using System.IO;
using System.Linq;
using Content.Server._DeepLagoon.GuardTurret;
using Content.Server._NF.Bank;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Radio;
using Content.Server.Wires;
using Content.Shared.Construction.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Emag.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.Power;
using Content.Shared.Radio.Components;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Wires;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class GuardTurretTests
{
    private const string Standard = "WeaponTurretDLGuardStandart";
    private const string Loaded = "WeaponTurretDLGuardStandartPreloaded";
    private const string Poi = "WeaponTurretDLGuardPOI";
    private const string Pack = "WeaponTurretDLGuardStandartPacked";
    private const string Slot = "gun_magazine";

    [TestPrototypes]
    public const string Prototypes = """
        - type: entity
          id: DLGuardTestTarget
          components:
          - type: Physics
            bodyType: Static
          - type: Fixtures
            fixtures:
              body:
                shape: !type:PhysShapeCircle
                  radius: 0.35
                layer: [ MobLayer ]
                mask: [ MobMask ]
          - type: MobState
          - type: MobThresholds
            thresholds:
              0: Alive
              15: Critical
              100: Dead
          - type: Damageable
            damageContainer: Biological
        """;

    public sealed class GuardRadioTestSystem : EntitySystem
    {
        public EntityUid Receiver;
        public readonly List<string> Reports = new();

        public override void Initialize()
        {
            SubscribeLocalEvent<ActiveRadioComponent, RadioReceiveEvent>(
                (Entity<ActiveRadioComponent> ent, ref RadioReceiveEvent ev) =>
                {
                    if (ent.Owner == Receiver && ev.Channel.ID == "Traffic")
                        Reports.Add(ev.OriginalChatMsg.Message);
                });
        }
    }

    private static EntityCoordinates At(TestMapData map, int x, int y = 0) =>
        new(map.Grid, x + .5f, y + .5f);

    private static GuardRadioTestSystem Prepare(IEntityManager em, TestMapData map)
    {
        var maps = em.System<SharedMapSystem>();
        for (var x = 0; x <= 12; x++)
        for (var y = 0; y <= 2; y++)
            maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);
        em.System<AtmosphereSystem>().SetSafeGridAtmosphere(map.Grid);
        var radio = em.System<GuardRadioTestSystem>();
        radio.Reports.Clear();
        radio.Receiver = em.SpawnAttachedTo(null, At(map, 1, 2));
        em.AddComponent<ActiveRadioComponent>(radio.Receiver).Channels.Add("Traffic");
        return radio;
    }

    private static void Attack(IEntityManager em, EntityUid turret, EntityUid? actor, int damage = 1) =>
        em.System<DamageableSystem>().TryChangeDamage(turret,
            new DamageSpecifier { DamageDict = { ["Blunt"] = damage } }, true, origin: actor);

    private static void Emag(IEntityManager em, EntityUid door, EntityUid actor)
    {
        var ev = new GotEmaggedEvent(actor, EmagType.Access);
        em.EventBus.RaiseLocalEvent(door, ref ev);
    }

    private static float Charge(IEntityManager em, EntityUid uid)
    {
        var ev = new GetChargeEvent();
        em.EventBus.RaiseLocalEvent(uid, ref ev);
        return ev.CurrentCharge;
    }

    private static int Rounds(IEntityManager em, EntityUid turret)
    {
        var mag = em.System<ItemSlotsSystem>().GetItemOrNull(turret, Slot);
        if (mag == null)
            return 0;
        var count = new GetAmmoCountEvent();
        em.EventBus.RaiseLocalEvent(mag.Value, ref count);
        return count.Count;
    }

    [Test]
    public async Task PlacementOwnershipAndRegistration()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var radio = Prepare(em, map);
            var door = em.SpawnAttachedTo("Airlock", At(map, 3));
            var shutter = em.SpawnAttachedTo("ShuttersNormal", At(map, 10));
            var distant = em.SpawnAttachedTo("BlastDoor", At(map, 11));
            var pack = em.SpawnAttachedTo(Pack, At(map, 0));
            var owner = em.SpawnAttachedTo("MobHuman", At(map, 1));
            var other = em.SpawnAttachedTo("MobHuman", At(map, 2));
            var identity = em.EnsureComponent<BankCharacterComponent>(owner);
            identity.User = Guid.NewGuid();
            identity.Profile = 1;
            var alternate = em.EnsureComponent<BankCharacterComponent>(other);
            alternate.User = identity.User;
            alternate.Profile = 2;
            var tool = em.SpawnAttachedTo("Multitool", At(map, 1));
            Assert.That(em.System<SharedHandsSystem>().TryPickup(owner, tool), Is.True);
            Assert.That(em.System<SharedInteractionSystem>().InteractUsing(owner, tool, pack, At(map, 0)), Is.True);
            var turret = em.System<EntityLookupSystem>().GetEntitiesInRange<GuardTurretComponent>(At(map, 0), 1).Single();
            var guard = turret.Comp;
            Assert.That(em.GetComponent<MetaDataComponent>(turret).EntityPrototype.ID, Is.EqualTo(Standard));
            Assert.That(guard.Doors, Is.EquivalentTo(new[] { door, shutter }));
            Assert.That(guard.Installer, Is.EqualTo(owner));
            Assert.That(Rounds(em, turret), Is.Zero);
            Assert.That(Charge(em, turret), Is.EqualTo(1000));
            Emag(em, door, owner);
            Attack(em, turret, owner);
            Attack(em, turret, null);
            Emag(em, distant, other);
            Assert.That(guard.Targets, Is.Empty);
            Assert.That(radio.Reports, Is.Empty);

            Emag(em, shutter, other);
            Assert.That(guard.Targets[other], Is.EqualTo(GuardResponse.Intrusion));
            var transforms = em.System<SharedTransformSystem>();
            transforms.Unanchor(turret);
            Attack(em, turret, other);
            Emag(em, door, other);
            Assert.That(guard.Targets, Is.Empty);
            Assert.That(guard.Doors, Is.Empty);
            transforms.SetCoordinates(turret, At(map, 1));
            Assert.That(transforms.AnchorEntity(turret), Is.True);
            Assert.That(guard.Doors, Does.Contain(distant));
            Attack(em, turret, owner);
            alternate.Profile = identity.Profile;
            Attack(em, turret, other);
            Assert.That(guard.Targets, Is.Empty);
            alternate.Profile = 2;
            Attack(em, turret, other);
            Assert.That(guard.Targets[other], Is.EqualTo(GuardResponse.DefensiveStun));

            var loader = em.System<MapLoaderSystem>();
            using var writer = new StringWriter();
            Assert.That(loader.TrySaveEntity(turret, writer), Is.True);
            Assert.That(loader.TryLoadEntity(new StringReader(writer.ToString()), "guard turret", out var copy), Is.True);
            var saved = em.GetComponent<GuardTurretComponent>(copy.Value.Owner);
            Assert.That((saved.OwnerUser, saved.OwnerProfile), Is.EqualTo((identity.User, identity.Profile)));
            Assert.That(saved.Installer, Is.Null);
            Assert.That(saved.Targets, Is.Empty);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("Wirecutter", WiresAction.Cut)]
    [TestCase("Multitool", WiresAction.Pulse)]
    public async Task WireAttemptFiresOneHarmlessBoltAndStops(string toolId, WiresAction action)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid turret = default, user = default, door = default;
        GuardRadioTestSystem radio = null;
        await pair.Server.WaitAssertion(() =>
        {
            radio = Prepare(em, map);
            turret = em.SpawnAttachedTo(Loaded, At(map, 0));
            door = em.SpawnAttachedTo("Airlock", At(map, 4));
            user = em.SpawnAttachedTo("MobHuman", At(map, 3));
            var tool = em.SpawnAttachedTo(toolId, At(map, 3));
            Assert.That(em.System<SharedHandsSystem>().TryPickup(user, tool), Is.True);
            Assert.That(em.System<SharedWiresSystem>().TogglePanel(door, em.GetComponent<WiresPanelComponent>(door), true, user), Is.True);
            var wires = em.GetComponent<WiresComponent>(door);
            var index = wires.WiresList.FindIndex(w => w.Action == null);
            if (index < 0)
                index = 0;
            void Wire(int id, WiresAction op) =>
                em.EventBus.RaiseLocalEvent(door, new WiresActionMessage(id, op) { Actor = user, UiKey = WiresUiKey.Key });
            Wire(-1, action);
            var mend = new WireActionStartedEvent(user, WiresAction.Mend);
            em.EventBus.RaiseLocalEvent(door, ref mend);
            Assert.That(radio.Reports, Is.Empty);
            Wire(index, action);
            Assert.That(em.GetComponent<GuardTurretComponent>(turret).Targets[user], Is.EqualTo(GuardResponse.Intrusion));
            Assert.That(radio.Reports, Is.EqualTo(new[] { Loc.GetString("dl-guard-turret-intrusion",
                ("target", em.GetComponent<MetaDataComponent>(user).EntityName)) }));
        });
        var ticks = pair.Server.ResolveDependency<IGameTiming>().TickRate;
        await pair.RunTicksSync(3 * ticks);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<StunnedComponent>(user), Is.True);
            Assert.That(em.GetComponent<DamageableComponent>(user).TotalDamage.Float(), Is.Zero);
            Assert.That(Charge(em, turret), Is.EqualTo(800));
            Assert.That(Rounds(em, turret), Is.EqualTo(20));
            Assert.That(em.GetComponent<GuardTurretComponent>(turret).Targets, Is.Empty);
        });
        await pair.RunTicksSync(4 * ticks);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<StunnedComponent>(user), Is.False);
            Assert.That(Charge(em, turret), Is.EqualTo(800));
            Emag(em, door, user);
            Assert.That(radio.Reports, Has.Count.EqualTo(2));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(Loaded)]
    [TestCase(Poi)]
    public async Task AttackerTakesPriorityAndFireStopsOnOwnCriticalHit(string id)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid turret = default, attacker = default, intruder = default;
        GuardRadioTestSystem radio = null;
        await pair.Server.WaitAssertion(() =>
        {
            radio = Prepare(em, map);
            turret = em.SpawnAttachedTo(id, At(map, 0));
            attacker = em.SpawnAttachedTo("DLGuardTestTarget", At(map, 3));
            intruder = em.SpawnAttachedTo("MobHuman", At(map, 0, 2));
            Emag(em, em.SpawnAttachedTo("ShuttersNormal", At(map, 1, 2)), intruder);
            Attack(em, turret, attacker);
            Attack(em, turret, attacker);
            Assert.That(radio.Reports, Has.Count.EqualTo(2));
            Assert.That(radio.Reports[1], Is.EqualTo(Loc.GetString("dl-guard-turret-lethal",
                ("target", em.GetComponent<MetaDataComponent>(attacker).EntityName))));
        });
        await pair.RunTicksSync(5 * pair.Server.ResolveDependency<IGameTiming>().TickRate);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.System<MobStateSystem>().IsCritical(attacker), Is.True);
            Assert.That(em.GetComponent<DamageableComponent>(attacker).TotalDamage.Float(), Is.EqualTo(20));
            Assert.That(radio.Reports, Has.Count.EqualTo(3));
            Assert.That(radio.Reports.Last(), Is.EqualTo(Loc.GetString("dl-guard-turret-critical")));
            Assert.That(em.GetComponent<GuardTurretComponent>(turret).Targets, Is.Empty);
            if (id == Loaded)
            {
                Assert.That(Rounds(em, turret), Is.EqualTo(18));
                Assert.That(Charge(em, turret), Is.EqualTo(800));
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LastRoundFallsBackToStunAndMagazineCanBeReplaced()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid turret = default, user = default;
        GuardRadioTestSystem radio = null;
        await pair.Server.WaitAssertion(() =>
        {
            radio = Prepare(em, map);
            turret = em.SpawnAttachedTo(Loaded, At(map, 0));
            user = em.SpawnAttachedTo("MobHuman", At(map, 3));
            var mag = em.System<ItemSlotsSystem>().GetItemOrNull(turret, Slot).Value;
            var take = new TakeAmmoEvent(19, new(), At(map, 6), turret);
            em.EventBus.RaiseLocalEvent(mag, take);
            Assert.That(Rounds(em, turret), Is.EqualTo(1));
            Attack(em, turret, user);
        });
        await pair.RunTicksSync(4 * pair.Server.ResolveDependency<IGameTiming>().TickRate);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(Rounds(em, turret), Is.Zero);
            Assert.That(em.HasComponent<StunnedComponent>(user), Is.True);
            Assert.That(Charge(em, turret), Is.EqualTo(800));
            Assert.That(radio.Reports, Has.Count.EqualTo(2));
            Assert.That(radio.Reports.Last(), Is.EqualTo(Loc.GetString("dl-guard-turret-fallback",
                ("target", em.GetComponent<MetaDataComponent>(user).EntityName))));
            var slots = em.System<ItemSlotsSystem>();
            Assert.That(slots.TryEject(turret, Slot, null, out _), Is.True);
            Assert.That(slots.TryInsert(turret, Slot, em.SpawnAttachedTo("Magazine762x51mmFMJ", At(map, 1)), null), Is.False);
            Assert.That(slots.TryInsert(turret, Slot, em.SpawnAttachedTo("Magazine762x51mmPlasteelAP", At(map, 1)), null), Is.True);
            Assert.That(Rounds(em, turret), Is.EqualTo(20));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TaserRequiresChargeAndOnlyRechargesOnThePowerGrid()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid turret = default, user = default;
        await pair.Server.WaitAssertion(() =>
        {
            Prepare(em, map);
            turret = em.SpawnAttachedTo(Standard, At(map, 0));
            user = em.SpawnAttachedTo("MobHuman", At(map, 3));
            em.System<BatterySystem>().SetCharge(turret, 0);
            Attack(em, turret, user);
        });
        var ticks = pair.Server.ResolveDependency<IGameTiming>().TickRate;
        await pair.RunTicksSync(4 * ticks);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(Charge(em, turret), Is.Zero);
            Assert.That(em.HasComponent<StunnedComponent>(user), Is.False);
            em.SpawnAttachedTo("APCBasic", At(map, 0, 1));
            em.SpawnAttachedTo("CableApcExtension", At(map, 0, 1));
        });
        await pair.RunTicksSync(ticks);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<ApcPowerReceiverComponent>(turret).Powered, Is.True);
            Assert.That(em.GetComponent<BatterySelfRechargerComponent>(turret).AutoRechargeRate, Is.EqualTo(40));
        });
        await pair.RunTicksSync(6 * ticks);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(Charge(em, turret), Is.LessThan(200));
            Assert.That(em.HasComponent<StunnedComponent>(user), Is.True);
            em.System<SharedTransformSystem>().Unanchor(turret);
            Assert.That(em.GetComponent<BatterySelfRechargerComponent>(turret).AutoRecharge, Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WallBlocksFireAndSomeoneElsesCriticalHitDoesNotProduceAReport()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid turret = default, attacker = default;
        GuardRadioTestSystem radio = null;
        await pair.Server.WaitAssertion(() =>
        {
            radio = Prepare(em, map);
            turret = em.SpawnAttachedTo(Loaded, At(map, 0));
            attacker = em.SpawnAttachedTo("DLGuardTestTarget", At(map, 3));
            em.SpawnAttachedTo("WallSolid", At(map, 1));
            Attack(em, turret, attacker);
        });
        await pair.RunTicksSync(4 * pair.Server.ResolveDependency<IGameTiming>().TickRate);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(Rounds(em, turret), Is.EqualTo(20));
            Attack(em, attacker, null, 20);
            Assert.That(em.System<MobStateSystem>().IsCritical(attacker), Is.True);
            Assert.That(radio.Reports, Has.Count.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(Standard, 750)]
    [TestCase(Loaded, 750)]
    [TestCase(Poi, 2250)]
    public async Task DurabilityAndAnchorability(string id, int hp)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        EntityUid turret = default;
        await pair.Server.WaitAssertion(() =>
        {
            turret = em.SpawnAttachedTo(id, At(map, 0));
            Assert.That(em.HasComponent<AnchorableComponent>(turret), Is.EqualTo(id != Poi));
            Attack(em, turret, null, hp - 1);
            Assert.That(em.IsQueuedForDeletion(turret), Is.False);
            Attack(em, turret, null);
        });
        await pair.RunTicksSync(2);
        await pair.Server.WaitAssertion(() => Assert.That(em.Deleted(turret), Is.True));
        await pair.CleanReturnAsync();
    }
}
