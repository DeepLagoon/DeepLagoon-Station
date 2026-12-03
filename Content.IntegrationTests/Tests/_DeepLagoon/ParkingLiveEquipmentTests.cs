using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server.Construction;
using Content.Server.Construction.Components;
using Content.Shared.Materials.OreSilo;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Wires;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ParkingLiveEquipmentTests
{
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task PausedMachineRemainsUsableAfterParkingSnapshot(bool incremental, bool externalSilo)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var source = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var maps = entities.System<SharedMapSystem>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        IEnumerator writer = null!;
        string yaml = null!;
        EntityUid destination = default, restored = default, restoredMachine = default;
        MapId staged = default;
        await pair.Server.WaitAssertion(() =>
        {
            entities.RunMapInit(source.Grid, entities.GetComponent<MetaDataComponent>(source.Grid));
            destination = entities.GetComponent<TransformComponent>(source.Grid).MapUid!.Value;
            var machine = entities.SpawnEntity("IndustrialFurnaceEconomyCompact", source.GridCoords);
            Assert.That(entities.GetComponent<TransformComponent>(machine).Anchored, Is.True);
            var silo = entities.SpawnEntity("MachineMaterialSilo", externalSilo
                ? new EntityCoordinates(destination, new Vector2(20, 0)) : source.GridCoords);
            typeof(OreSiloClientComponent).GetField(nameof(OreSiloClientComponent.Silo))!
                .SetValue(entities.GetComponent<OreSiloClientComponent>(machine), silo);
            typeof(OreSiloComponent).GetField(nameof(OreSiloComponent.Clients))!
                .SetValue(entities.GetComponent<OreSiloComponent>(silo), new System.Collections.Generic.HashSet<EntityUid> { machine });
            if (!externalSilo)
            {
                var outside = entities.SpawnEntity(null, new EntityCoordinates(destination, new Vector2(20, 0)));
                typeof(OreSiloClientComponent).GetField(nameof(OreSiloClientComponent.Silo))!
                    .SetValue(entities.EnsureComponent<OreSiloClientComponent>(outside), silo);
                typeof(OreSiloComponent).GetField(nameof(OreSiloComponent.Clients))!
                    .SetValue(entities.GetComponent<OreSiloComponent>(silo), new System.Collections.Generic.HashSet<EntityUid> { machine, outside });
            }
            var parking = entities.System<ParkingSystem>();
            parking.RegisterPurchasedShip(source.Grid, Guid.NewGuid(), 1000, "", "Captain");
            entities.GetComponent<ParkingShuttleComponent>(source.Grid).Parked = true;
            var hidden = maps.CreateMap(out var hiddenId);
            maps.SetPaused(hiddenId, true);
            entities.System<SharedTransformSystem>().SetCoordinates(source.Grid, new EntityCoordinates(hidden, Vector2.Zero));
            writer = ((IEnumerable) typeof(ParkingSystem).GetMethod("SerializeSnapshotSteps", flags)!
                .Invoke(parking, new object[] { source.Grid.Owner, false, true, true })!).GetEnumerator();
        });
        try
        {
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (yaml == null && deadline.Elapsed < TimeSpan.FromSeconds(60))
            {
                await pair.Server.WaitAssertion(() =>
                {
                    Assert.That(writer.MoveNext(), Is.True);
                    if (writer.Current is { } result) yaml = (string) result.GetType().GetProperty("Data")!.GetValue(result)!;
                });
                await pair.RunTicksSync(1);
                // Encoding and writer preparation use real background workers;
                // simulated ticks alone do not give them a bounded time to finish.
                if (yaml == null)
                    await Task.Delay(1);
            }
            await pair.Server.WaitAssertion(() => Assert.That(yaml, Is.Not.Null));
        }
        finally { await pair.Server.WaitPost(() => (writer as IDisposable)?.Dispose()); }

        if (incremental)
        {
            MapLoaderSystem.IncrementalGridLoad load = null!;
            await pair.Server.WaitPost(() =>
            {
                maps.CreateMap(out staged, runMapInit: false);
                maps.SetPaused(staged, true);
                load = entities.System<MapLoaderSystem>().BeginIncrementalGridLoad(staged, () => new StringReader(yaml),
                    new DeserializationOptions { LogInvalidEntities = false }, allowPostMapInit: true);
            });
            using (load)
            {
                var more = true;
                for (var tick = 0; tick < 3000 && more; tick++)
                {
                    await pair.Server.WaitPost(() => more = load.MoveNext());
                    await pair.RunTicksSync(1);
                }
                await pair.Server.WaitAssertion(() =>
                {
                    Assert.That(load.Completed, Is.True);
                    restored = load.Grid!.Value.Owner;
                    foreach (var _ in (IEnumerable) typeof(ParkingSystem).GetMethod("RestoreSnapshotEquipmentSteps", flags)!
                                 .Invoke(entities.System<ParkingSystem>(), new object[] { restored, true })!) { }
                });
            }
        }
        else
            await pair.Server.WaitPost(() => restored = entities.System<ParkingSystem>().LoadSnapshot(yaml));

        await pair.Server.WaitAssertion(() => entities.System<SharedTransformSystem>().SetCoordinates(restored,
            new EntityCoordinates(destination, new Vector2(10, 0))));
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            var machine = entities.EntityQuery<MetaDataComponent, TransformComponent>(true)
                .Single(entry => entry.Item2.GridUid == restored && entry.Item1.EntityPrototype?.ID == "IndustrialFurnaceEconomyCompact").Item1.Owner;
            restoredMachine = machine;
            Assert.That(entities.GetComponent<MetaDataComponent>(machine).EntityPaused, Is.False);
            Assert.That(entities.GetComponent<TransformComponent>(machine).Anchored, Is.True);
            Assert.That(entities.HasComponent<OreSiloClientComponent>(machine), Is.True);
            var linkedSilo = entities.GetComponent<OreSiloClientComponent>(machine).Silo;
            if (externalSilo)
                Assert.That(linkedSilo, Is.Null, "A silo outside the saved grid must not leave an invalid link that blocks discovery and reconnection.");
            else
            {
                Assert.That(linkedSilo, Is.Not.Null);
                Assert.That(entities.GetComponent<OreSiloComponent>(linkedSilo!.Value).Clients, Is.EquivalentTo(new[] { machine }),
                    "Preserve the internal client, removing references to clients outside the saved grid.");
            }
            Assert.That(entities.GetComponent<ConstructionComponent>(machine).Node, Is.EqualTo("machine"));
            Assert.That(entities.System<ConstructionSystem>().GetCurrentNode(machine), Is.Not.Null);
            var found = new System.Collections.Generic.HashSet<Entity<OreSiloClientComponent>>();
            entities.System<EntityLookupSystem>().GetEntitiesInRange(entities.GetComponent<TransformComponent>(machine).Coordinates, 5, found);
            Assert.That(found.Any(ent => ent.Owner == machine), Is.True, "Silo discovery must find the recalled machine in the spatial index.");
            var coordinates = entities.GetComponent<TransformComponent>(machine).Coordinates;
            var actor = entities.SpawnEntity("MobHuman", coordinates);
            var crowbar = entities.SpawnEntity("Crowbar", coordinates);
            Assert.That(entities.System<SharedHandsSystem>().TryPickupAnyHand(actor, crowbar), Is.True);
            Assert.That(entities.System<SharedWiresSystem>().TogglePanel(machine, entities.GetComponent<WiresPanelComponent>(machine), true), Is.True);
            Assert.That(entities.System<SharedInteractionSystem>().InteractUsing(actor, crowbar, machine, coordinates), Is.True,
                "The normal construction interaction must accept a crowbar after recall.");
        });
        await pair.RunSeconds(3);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(restoredMachine), Is.False, "Actual deconstruction must replace the recalled machine with its frame.");
            Assert.That(entities.EntityQuery<MetaDataComponent, TransformComponent>(true)
                .Any(entry => entry.Item2.GridUid == restored && entry.Item1.EntityPrototype?.ID == "MachineFrame"), Is.True);
            entities.DeleteEntity(restored);
            if (incremental) entities.DeleteEntity(maps.GetMap(staged));
        });
        await pair.CleanReturnAsync();
    }
}
