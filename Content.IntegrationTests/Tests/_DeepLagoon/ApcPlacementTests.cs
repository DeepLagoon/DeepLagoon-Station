using System;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._DeepLagoon.Construction;
using Content.Shared.Charges.Components;
using Content.Shared.DoAfter;
using Content.Shared.Maps;
using Content.Shared.RCD;
using Content.Shared.RCD.Components;
using Content.Shared.RCD.Systems;
using Content.Shared.Stacks;
using Content.Shared.Tiles;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ApcPlacementTests : InteractionTest
{
    [Test]
    public async Task FrameBlocksNewConstructionButCanBeCompleted()
    {
        await StartConstruction("APC");
        await InteractUsing(Steel, 3);
        AssertPrototype("APCFrame");
        await StartConstruction("APC", shouldSucceed: false);
        await InteractUsing("APCElectronics");
        AssertPrototype("APCConstructed");
        await StartConstruction("APC", shouldSucceed: false);

        // A stale construction ghost must also be rejected on the server before splitting steel.
        var steel = await PlaceInHands(Steel, 3);
        Task<bool> attempt = default!;
        await Server.WaitPost(() => attempt = SConstruction.TryStartStructureConstruction(SPlayer, "APC",
            SEntMan.GetCoordinates(TargetCoords), Angle.FromDegrees(180), senderSession: ServerSession));
        Assert.That(attempt.IsCompletedSuccessfully, Is.True);
        Assert.That(await attempt, Is.False);
        Assert.That(SEntMan.GetComponent<StackComponent>(SEntMan.GetEntity(steel)).Count, Is.EqualTo(3));
    }

    [Test]
    public async Task WrenchRechecksOccupancyAtCompletionAndAllowsReattachmentAfterRemoval()
    {
        await SpawnTarget("APCBasic");
        await InteractUsing(Wrench);
        var apc = STarget!.Value;
        var transform = SEntMan.GetComponent<TransformComponent>(apc);
        Assert.That(transform.Anchored, Is.False);
        await Interact(awaitDoAfters: false);
        Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1));
        EntityUid frame = default;
        await Server.WaitPost(() => frame = SEntMan.SpawnAtPosition("APCFrame", transform.Coordinates));
        await AwaitDoAfters();
        Assert.That(transform.Anchored, Is.False);
        await Interact(awaitDoAfters: false);
        Assert.That(ActiveDoAfters.Any(), Is.False);
        await Server.WaitPost(() => SEntMan.DeleteEntity(frame));
        await Interact();
        Assert.That(transform.Anchored, Is.True);
    }
}

[TestFixture, NonParallelizable]
public sealed class ApcPlacementRcdTests
{
    [Test]
    public async Task RcdChecksOnlyTheTargetTileAndChargesOnlyForTheFirstCompletion()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var grid = map.Grid.Owner;
            var plating = pair.Server.ResolveDependency<ITileDefinitionManager>()["Plating"];
            maps.SetTile(grid, map.Grid.Comp, Vector2i.Zero, new Tile(plating.TileId));
            maps.SetTile(grid, map.Grid.Comp, new Vector2i(1, 0), new Tile(plating.TileId));
            var coords = new EntityCoordinates(grid, new Vector2(0.5f, 0.5f));
            var tool = em.SpawnAtPosition("RCD", coords);
            var rcd = em.GetComponent<RCDComponent>(tool);
            var system = em.System<RCDSystem>();
            ProtoId<RCDPrototype> id = "BaseAPC";
            var recipe = pair.Server.ResolveDependency<IPrototypeManager>().Index(id);
#pragma warning disable RA0002 // Select the operation and observe the tool's charge count.
            rcd.ProtoId = id;
            int Charges() => em.GetComponent<LimitedChargesComponent>(tool).Charges;
#pragma warning restore RA0002
            Assert.That(system.TryGetMapGridData(coords, out var data), Is.True);
            var wall = em.SpawnAtPosition("WallPlastitaniumOutpost", coords);
            bool Allowed() => system.IsRCDOperationStillValid(tool, rcd, data.Value, wall, tool, false);

            em.SpawnAtPosition("APCBasic", new EntityCoordinates(grid, new Vector2(1.5f, 0.5f)));
            em.SpawnAtPosition("Poweredlight", coords);
            Assert.That(Allowed(), Is.True);
            foreach (var prototype in new[] { "APCBasic", "APCHighCapacity", "APCConstructed", "APCFrame" })
            {
                var existing = em.SpawnAtPosition(prototype, coords);
                Assert.That(Allowed(), Is.False, prototype);
                em.DeleteEntity(existing);
                Assert.That(Allowed(), Is.True, prototype);
            }

            void Complete(Direction direction)
            {
                var ev = new RCDDoAfterEvent(em.GetNetCoordinates(coords), direction, recipe.ID, recipe.Cost);
                var args = new DoAfterArgs(em, tool, TimeSpan.Zero, ev, tool, target: wall);
                ev.DoAfter = new Content.Shared.DoAfter.DoAfter(0, args, TimeSpan.Zero);
                em.EventBus.RaiseLocalEvent(tool, ev);
            }

            var initial = Charges();
            Complete(Direction.South);
            Complete(Direction.North);
            Assert.That(Charges(), Is.EqualTo(initial - recipe.Cost));
            Assert.That(maps.GetAnchoredEntities(map.Grid, coords).Count(uid => em.HasComponent<WallApcComponent>(uid)), Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }
}
