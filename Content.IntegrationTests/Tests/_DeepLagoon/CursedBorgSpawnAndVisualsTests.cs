using System.Linq;
using Content.Server.Ghost.Roles;
using Content.Server.Ghost.Roles.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Events;
using Content.Shared.PowerCell;
using Content.Shared.Silicons.Borgs;
using Content.Shared.Silicons.Borgs.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

/// <summary>
/// Regression coverage for admin-spawned cursed borg chassis:
/// positronic brain, power cell, ghost takeover and synchronized movement/LED visuals.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class CursedBorgSpawnAndVisualsTests
{
    private static readonly string[] CursedChassis =
    [
        "DLCursedBorgGenericBadBoy",
        "DLCursedBorgGenericRaptorPC",
        "DLCursedBorgMiningCargoHound",
        "DLCursedBorgMiningRaptorCargo",
        "DLCursedBorgEngineeringEngHound",
        "DLCursedBorgEngineeringDrake",
        "DLCursedBorgEngineeringRaptor",
        "DLCursedBorgJanitorRaptor",
        "DLCursedBorgMedicalDrake",
        "DLCursedBorgMedicalRaptor",
        "DLCursedBorgServiceDrake"
    ];

    [TestCase(false)]
    [TestCase(true)]
    public async Task CursedBorgsSpawnWithBrainPowerAndSyncedMovementVisuals(bool ghost)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();

        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var containers = entities.System<SharedContainerSystem>();
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();

            var roles = entities.System<GhostRoleSystem>();
            foreach (var model in CursedChassis)
            {
                var id = ghost ? model + "GhostRole" : model;
                var uid = entities.SpawnAttachedTo(id, map.GridCoords);

                Assert.That(containers.TryGetContainer(uid, "borg_brain", out var brainSlot), Is.True, id);
                Assert.That(brainSlot, Is.InstanceOf<ContainerSlot>(), id);
                var brain = ((ContainerSlot) brainSlot!).ContainedEntity;
                Assert.That(brain, Is.Not.Null, id);
                Assert.That(entities.HasComponent<BorgBrainComponent>(brain!.Value), Is.True, id);

                Assert.That(containers.TryGetContainer(uid, "cell_slot", out var cellSlot), Is.True, id);
                Assert.That(cellSlot, Is.InstanceOf<ContainerSlot>(), id);
                var cell = ((ContainerSlot) cellSlot!).ContainedEntity;
                Assert.That(cell, Is.Not.Null, id);
                Assert.That(entities.HasComponent<PowerCellComponent>(cell!.Value), Is.True, id);

                Assert.That(entities.TryGetComponent<GhostRoleComponent>(uid, out var ghostRole), Is.EqualTo(ghost), id);
                if (ghost)
                {
                    Assert.That(ghostRole!.RequiresBorgBrain, Is.True, id);
                    var regular = prototypes.Index<EntityPrototype>(model);
                    var variant = prototypes.Index<EntityPrototype>(id);
                    Assert.That(variant.Name, Is.EqualTo(regular.Name), id);
                    Assert.That(variant.EditorSuffix, Is.Not.EqualTo(regular.EditorSuffix), id);
                    Assert.That(ghostRole.RoleName, Is.EqualTo(regular.Name), id);
                }
                Assert.That(entities.HasComponent<GhostTakeoverAvailableComponent>(uid), Is.EqualTo(ghost), id);
                Assert.That(roles.GetGhostRolesInfo(null).Count(role => role.PreviewEntity == entities.GetNetEntity(uid)),
                    Is.EqualTo(ghost ? 1 : 0), id);
                Assert.That(entities.HasComponent<SpriteMovementComponent>(uid), Is.True, id);
                Assert.That(entities.HasComponent<SyncSpriteComponent>(uid), Is.True, id);

                var subtypeId = entities.GetComponent<BorgSwitchableSubtypeComponent>(uid).BorgSubtype;
                Assert.That(subtypeId, Is.Not.Null, id);
                var subtype = prototypes.Index(subtypeId!.Value);
                var chassis = entities.GetComponent<BorgChassisComponent>(uid);
                Assert.That(chassis.HasMindState, Is.EqualTo(subtype.HasMindState), id);
                Assert.That(chassis.NoMindState, Is.EqualTo(subtype.NoMindState), id);
            }
        });

        await pair.RunTicksSync(20);

        await pair.Client.WaitAssertion(() =>
        {
            var entities = pair.Client.EntMan;
            var prototypes = pair.Client.ResolveDependency<IPrototypeManager>();
            var found = 0;

            foreach (var uid in entities.GetEntities())
            {
                if (!entities.HasComponent<BorgSwitchableSubtypeComponent>(uid))
                    continue;

                var prototypeId = entities.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID;
                if (prototypeId is null || !prototypeId.StartsWith("DLCursedBorg", StringComparison.Ordinal))
                    continue;

                found++;
                Assert.That(entities.HasComponent<SyncSpriteComponent>(uid), Is.True, prototypeId);
                Assert.That(entities.TryGetComponent<SpriteComponent>(uid, out var sprite), Is.True, prototypeId);
                Assert.That(sprite!.BaseRSI, Is.Not.Null, prototypeId);

                var subtype = prototypes.Index(entities.GetComponent<BorgSwitchableSubtypeComponent>(uid).BorgSubtype!.Value);
                var chassis = entities.GetComponent<BorgChassisComponent>(uid);
                Assert.That(sprite.BaseRSI!.TryGetState(new RSI.StateId(chassis.HasMindState), out _), Is.True, prototypeId);
                Assert.That(sprite.BaseRSI.TryGetState(new RSI.StateId(chassis.NoMindState), out _), Is.True, prototypeId);

                var movement = entities.GetComponent<SpriteMovementComponent>(uid);
                if (subtype.DisableMovementVisuals || subtype.BodyMovementState == subtype.BodyState)
                {
                    Assert.That(movement.MovementLayers, Is.Empty, prototypeId);
                    Assert.That(movement.NoMovementLayers, Is.Empty, prototypeId);
                    continue;
                }

                Assert.That(movement.MovementLayers.Keys,
                    Is.EquivalentTo(new[] { "movement", "movement_light", "movement_lightstatus" }), prototypeId);
                foreach (var layer in movement.MovementLayers.Values.Concat(movement.NoMovementLayers.Values))
                {
                    Assert.That(layer.State, Is.Not.Null, prototypeId);
                    Assert.That(sprite.BaseRSI.TryGetState(new RSI.StateId(layer.State!), out _), Is.True,
                        $"{prototypeId}: movement state '{layer.State}'");
                }
            }

            Assert.That(found, Is.EqualTo(CursedChassis.Length),
                $"Expected {CursedChassis.Length} cursed chassis on client, found {found} (total entities: {entities.EntityCount})");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OnlyTheGhostVariantCanBeClaimed()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var session = pair.Server.PlayerMan.Sessions.Single();
            pair.Server.PlayerMan.SetAttachedEntity(session, entities.SpawnAttachedTo("MobObserver", map.GridCoords));
            var ordinary = entities.SpawnAttachedTo("DLCursedBorgGenericBadBoy", map.GridCoords);
            var available = entities.SpawnAttachedTo("DLCursedBorgGenericBadBoyGhostRole", map.GridCoords);
            var roles = entities.System<GhostRoleSystem>();
            Assert.That(roles.GetGhostRolesInfo(null).Any(r => r.PreviewEntity == entities.GetNetEntity(ordinary)), Is.False);
            roles.Request(session, entities.GetComponent<GhostRoleComponent>(available).Identifier);
            Assert.That(session.AttachedEntity, Is.EqualTo(available));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task SelectionUpdatesAllLayersForPlayerAndObserver(bool owner)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server.EntMan;
        var client = pair.Client.EntMan;
        EntityUid borg = default;
        NetEntity net = default;
        const BorgSwitchableTypeUiKey key = BorgSwitchableTypeUiKey.SelectBorgType;
        const string subtype = "dl_cursed_mining_cargohound";

        await pair.Server.WaitAssertion(() =>
        {
            borg = server.SpawnAttachedTo("PlayerBorgBattery", map.GridCoords);
            net = server.GetNetEntity(borg);
            var player = owner ? borg : server.SpawnAttachedTo("MobHuman", map.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), player);
        });
        await pair.RunTicksSync(16);

        if (owner)
        {
            await pair.Server.WaitAssertion(() =>
                Assert.That(server.System<SharedUserInterfaceSystem>().TryOpenUi(borg, key, borg), Is.True));
            await pair.RunTicksSync(12);
            await pair.Client.WaitAssertion(() =>
            {
                var uiSystem = client.System<SharedUserInterfaceSystem>();
                Assert.That(uiSystem.TryGetOpenUi(client.GetEntity(net), key, out var ui), Is.True);
                ui.SendPredictedMessage(new BorgSelectTypeMessage("mining", subtype));
            });
        }
        else
        {
            // No local prediction on another player's screen.
            await pair.Server.WaitPost(() => server.EventBus.RaiseLocalEvent(borg,
                new BorgSelectTypeMessage("mining", subtype) { Actor = borg, UiKey = key }));
        }

        await pair.RunTicksSync(12);
        await pair.Client.WaitAssertion(() => CheckLayers(false));
        await SetMoving(true);
        await pair.Client.WaitAssertion(() =>
        {
            CheckLayers(true);
            var uid = client.GetEntity(net);
            var appearance = client.System<AppearanceSystem>();
            appearance.QueueUpdate(uid, client.GetComponent<AppearanceComponent>(uid));
            appearance.FrameUpdate(0f);
            CheckLayers(true);
        });
        await SetMoving(false);
        await pair.Client.WaitAssertion(() => CheckLayers(false));
        await pair.CleanReturnAsync();

        async Task SetMoving(bool moving)
        {
            await pair.Server.WaitPost(() =>
            {
                var ev = new SpriteMoveEvent(moving);
                server.EventBus.RaiseLocalEvent(borg, ref ev);
            });
            await pair.RunTicksSync(10);
        }

        void CheckLayers(bool moving)
        {
            var uid = client.GetEntity(net);
            var sprite = client.GetComponent<SpriteComponent>(uid);
            var sprites = client.System<SpriteSystem>();
            var suffix = moving ? "Moving" : "";
            Assert.That(client.GetComponent<BorgSwitchableSubtypeComponent>(uid).BorgSubtype?.Id, Is.EqualTo(subtype));
            Assert.That(client.GetComponent<SpriteMovementComponent>(uid).IsMoving, Is.EqualTo(moving));
            Assert.That(State(BorgVisualLayers.Body), Is.EqualTo("CargoHound" + suffix));
            Assert.That(State(BorgVisualLayers.Light), Is.EqualTo("CargoHoundVis" + suffix));
            Assert.That(State(BorgVisualLayers.LightStatus), Is.EqualTo("CargoHoundLight" + suffix));

            string State(BorgVisualLayers layer) => sprites.LayerGetRsiState((uid, sprite), layer, default).Name;
        }
    }

    [TestCase("BorgChassisMiningBasic")]
    [TestCase("DLCursedBorgMiningRaptorCargo")]
    [TestCase("DLCursedBorgGenericBadBoy")]
    public async Task MovementWithoutDedicatedWalkFramesKeepsIdle(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server.EntMan;
        NetEntity net = default;
        await pair.Server.WaitPost(() => net = server.GetNetEntity(server.SpawnAttachedTo(prototype, map.GridCoords)));
        await pair.RunTicksSync(16);
        await pair.Server.WaitPost(() =>
        {
            var move = new SpriteMoveEvent(true);
            server.EventBus.RaiseLocalEvent(server.GetEntity(net), ref move);
        });
        await pair.RunTicksSync(10);
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client.EntMan;
            var uid = client.GetEntity(net);
            var sprites = client.System<SpriteSystem>();
            var sprite = client.GetComponent<SpriteComponent>(uid);
            var layer = sprites.LayerMapGet((uid, sprite), BorgVisualLayers.Body);
            var rsi = sprites.LayerGetEffectiveRsi((uid, sprite), layer);
            var state = sprites.LayerGetRsiState((uid, sprite), layer);
            var movement = client.GetComponent<SpriteMovementComponent>(uid);
            Assert.That(movement.IsMoving, Is.True);
            Assert.That(movement.MovementLayers, Is.Empty);
            Assert.That(rsi.TryGetState(state, out _), Is.True, state.Name);
        });
        await pair.CleanReturnAsync();
    }
}
