using System.Linq;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Gravity;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DragDrop;
using Robust.Shared.Audio.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class SolutionDragDropTests
{
    [TestCase(0)]
    [TestCase(5)]
    public async Task LimitedTargetOnlyPlaysSoundForTransferredVolume(int space)
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var barrel = entities.SpawnAttachedTo("MetalBarrelGrey", map.GridCoords);
            var beaker = entities.SpawnAttachedTo("Beaker", map.GridCoords);
            var user = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var solutions = entities.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(barrel, "tank", out var tank, out var target), Is.True);
            Assert.That(solutions.TryAddReagent(tank.Value, "Water", target.AvailableVolume - space), Is.True);
            Assert.That(solutions.TryGetSolution(beaker, "beaker", out var glass, out var source), Is.True);
            Assert.That(solutions.TryAddReagent(glass.Value, "Water", 15), Is.True);

            var before = entities.Count<AudioComponent>();
            var ev = new DragDropDraggedEvent(user, barrel);
            entities.EventBus.RaiseLocalEvent(beaker, ref ev);
            Assert.That(ev.Handled, Is.True);
            Assert.That(target.AvailableVolume.Float(), Is.Zero);
            Assert.That(source.Volume.Float(), Is.EqualTo(15 - space));
            Assert.That(entities.Count<AudioComponent>() - before, Is.EqualTo(space > 0 ? 1 : 0));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ChemMasterPoursIntoBufferWithEmptyAndOccupiedSlot()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        NetEntity machine = default, first = default, second = default;

        await pair.Server.WaitAssertion(() =>
        {
            var maps = entities.System<SharedMapSystem>();
            for (var i = 0; i < 3; i++)
                maps.SetTile(map.Grid, new Vector2i(i, 0), map.Tile.Tile);

            entities.System<GravitySystem>().EnableGravity(map.Grid);
            entities.System<AtmosphereSystem>().SetSafeGridAtmosphere(map.Grid);
            var user = entities.SpawnAttachedTo("MobHuman", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            pair.Server.PlayerMan.SetAttachedEntity(pair.Server.PlayerMan.Sessions.Single(), user);
            machine = entities.GetNetEntity(entities.SpawnAttachedTo("ChemMaster", new EntityCoordinates(map.Grid, 1.5f, 0.5f)));
            first = Beaker(30);
            second = Beaker(40);

            NetEntity Beaker(int amount)
            {
                var glass = entities.SpawnAttachedTo("Beaker", new EntityCoordinates(map.Grid, 0.9f, 0.5f));
                var solutions = entities.System<SharedSolutionContainerSystem>();
                Assert.That(solutions.TryGetSolution(glass, "beaker", out var solution, out _), Is.True);
                Assert.That(solutions.TryAddReagent(solution.Value, "Water", amount), Is.True);
                return entities.GetNetEntity(glass);
            }
        });
        await pair.RunTicksSync(20);

        foreach (var (dragged, expected) in new[] { (first, 30), (second, 70) })
        {
            await pair.Client.WaitPost(() =>
                pair.Client.EntMan.RaisePredictiveEvent(new DragDropRequestEvent(dragged, machine)));
            await pair.RunTicksSync(12);
            await pair.Server.WaitAssertion(() =>
            {
                var master = entities.GetEntity(machine);
                var glass = entities.GetEntity(dragged);
                var solutions = entities.System<SharedSolutionContainerSystem>();
                var slots = entities.System<ItemSlotsSystem>();
                Assert.That(solutions.TryGetSolution(master, "buffer", out _, out var buffer), Is.True);
                Assert.That(buffer.Volume.Float(), Is.EqualTo(expected));
                Assert.That(solutions.TryGetSolution(glass, "beaker", out _, out var source), Is.True);
                Assert.That(source.Volume.Float(), Is.Zero);
                Assert.That(entities.GetComponent<TransformComponent>(glass).ParentUid, Is.EqualTo(map.Grid.Owner));
                Assert.That(entities.System<SharedUserInterfaceSystem>().TryGetUiState<ChemMasterBoundUserInterfaceState>(
                    master, ChemMasterUiKey.Key, out var ui), Is.True);
                Assert.That(ui.BufferCurrentVolume.Value.Float(), Is.EqualTo(expected));

                if (dragged == first)
                {
                    Assert.That(slots.GetItemOrNull(master, "beakerSlot"), Is.Null);
                    Assert.That(slots.TryInsert(master, "beakerSlot", glass, null), Is.True);
                }
                else
                    Assert.That(slots.GetItemOrNull(master, "beakerSlot"), Is.EqualTo(entities.GetEntity(first)));
            });
            await pair.RunTicksSync(10);
        }

        await pair.CleanReturnAsync();
    }
}
