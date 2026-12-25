using System.Linq;
using Content.Server.Ghost.Roles.Components;
using Content.Shared.Movement.Components;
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

    [Test]
    public async Task CursedBorgsSpawnWithBrainPowerAndSyncedMovementVisuals()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();

        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var containers = entities.System<SharedContainerSystem>();
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();

            foreach (var id in CursedChassis)
            {
                var borg = entities.SpawnEntity(id, map.GridCoords);
                var uid = borg;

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

                Assert.That(entities.TryGetComponent<GhostRoleComponent>(uid, out var ghostRole), Is.True, id);
                Assert.That(ghostRole!.RequiresBorgBrain, Is.True, id);
                Assert.That(entities.HasComponent<GhostTakeoverAvailableComponent>(uid), Is.True, id);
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

                Assert.That(entities.HasComponent<SpriteMovementComponent>(uid), Is.EqualTo(!subtype.DisableMovementVisuals), prototypeId);
                if (!entities.TryGetComponent<SpriteMovementComponent>(uid, out var movement))
                    continue;

                Assert.That(movement.MovementLayers.ContainsKey("movement"), Is.True, prototypeId);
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
}
