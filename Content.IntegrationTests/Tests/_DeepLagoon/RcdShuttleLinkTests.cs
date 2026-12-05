using System.Reflection;
using System.Numerics;
using Content.Shared._DeepLagoon.Apartments;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Maps;
using Content.Shared.RCD.Components;
using Content.Shared.RCD.Systems;
using Content.Shared.Tiles;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class RcdShuttleLinkTests
{
    private static readonly FieldInfo LinkField = typeof(RCDComponent).GetField(nameof(RCDComponent.LinkedShuttleUid))!;

    private static EntityUid? Link(RCDComponent rcd) => (EntityUid?) LinkField.GetValue(rcd);

    [Test]
    public async Task StartupRejectsDeletedShuttleAndKeepsExistingAuthorization()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var deleted = em.SpawnEntity(null, map.GridCoords);
            em.DeleteEntity(deleted);

            (EntityUid Uid, RCDComponent Comp) MakeRcd(EntityUid target)
            {
                var uid = em.CreateEntityUninitialized(null, map.GridCoords);
                var rcd = em.AddComponent<RCDComponent>(uid);
                LinkField.SetValue(rcd, target);
                em.InitializeAndStartEntity(uid);
                return (uid, rcd);
            }

            var stale = MakeRcd(deleted);
            var valid = MakeRcd(map.Grid.Owner);
            Assert.That(Link(stale.Comp), Is.Null);
            Assert.That(Link(valid.Comp), Is.EqualTo(map.Grid.Owner));

            em.AddComponent<ShuttleDeedComponent>(map.Grid.Owner);
            var access = typeof(RCDSystem).GetMethod("HasRCDGridAccess", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.That(access.Invoke(em.System<RCDSystem>(), [stale.Uid, stale.Comp, map.Grid.Owner, stale.Uid, false]), Is.False);
            Assert.That(access.Invoke(em.System<RCDSystem>(), [valid.Uid, valid.Comp, map.Grid.Owner, valid.Uid, false]), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RemovingGridClearsPausedAndActiveToolsButKeepsOtherLinks(bool deleteEntity)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var target = em.System<SharedMapSystem>().CreateGridEntity(map.MapId);
            var activeUid = em.SpawnEntity(null, map.GridCoords);
            var pausedUid = em.SpawnEntity(null, map.GridCoords);
            var otherUid = em.SpawnEntity(null, map.GridCoords);
            var active = em.AddComponent<RCDComponent>(activeUid);
            var paused = em.AddComponent<RCDComponent>(pausedUid);
            var other = em.AddComponent<RCDComponent>(otherUid);
            LinkField.SetValue(active, target.Owner);
            LinkField.SetValue(paused, target.Owner);
            LinkField.SetValue(other, map.Grid.Owner);
            em.System<MetaDataSystem>().SetEntityPaused(pausedUid, true);

            if (deleteEntity)
                em.DeleteEntity(target);
            else
                em.RemoveComponent<MapGridComponent>(target);

            Assert.That(Link(active), Is.Null);
            Assert.That(Link(paused), Is.Null);
            Assert.That(Link(other), Is.EqualTo(map.Grid.Owner));
            Assert.That(em.EntityExists(activeUid), Is.True);
            Assert.That(em.EntityExists(pausedUid), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("FloorSteel", false)]
    [TestCase("FloorSteel", true)]
    [TestCase("Deconstruct", false)]
    [TestCase("Deconstruct", true)]
    public async Task UnownedGridsAllowAnyToolWhileOwnershipAndProtectionStillRestrictOperations(string recipe, bool linkedElsewhere)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var definitions = pair.Server.ResolveDependency<ITileDefinitionManager>();
            var grid = map.Grid.Owner;
            maps.SetTile(grid, map.Grid.Comp, Vector2i.Zero, new Tile(definitions["Plating"].TileId));
            var coordinates = new EntityCoordinates(grid, new Vector2(0.5f, 0.5f));
            var tool = em.SpawnEntity("RCD", coordinates);
            var rcd = em.GetComponent<RCDComponent>(tool);
#pragma warning disable RA0002 // Fixture selects an RCD operation.
            rcd.ProtoId = recipe;
#pragma warning restore RA0002
            var system = em.System<RCDSystem>();
            var otherGrid = maps.CreateGridEntity(map.MapId);
            EntityUid? initialLink = linkedElsewhere ? otherGrid.Owner : null;
            LinkField.SetValue(rcd, initialLink);
            Assert.That(system.TryGetMapGridData(coordinates, out var data), Is.True);

            bool Allowed() => system.IsRCDOperationStillValid(tool, rcd, data.Value, null, tool, popMsgs: false);

            Assert.That(Allowed(), Is.True, "Unowned grids allow both unlinked tools and tools linked to another shuttle");
            Assert.That(Link(rcd), Is.EqualTo(initialLink), "Working on an unowned grid must preserve existing authorization");

            em.AddComponent<ShuttleDeedComponent>(grid);
            Assert.That(Allowed(), Is.False, "A registered shuttle still requires matching authorization");
            LinkField.SetValue(rcd, grid);
            Assert.That(Allowed(), Is.True, "Matching authorization permits work on a registered shuttle");
            em.RemoveComponent<ShuttleDeedComponent>(grid);

            LinkField.SetValue(rcd, initialLink);
            em.AddComponent<ShipOwnershipComponent>(grid);
            Assert.That(Allowed(), Is.False, "Account ownership alone must also protect a shuttle");
            LinkField.SetValue(rcd, grid);
            Assert.That(Allowed(), Is.True);
            em.RemoveComponent<ShipOwnershipComponent>(grid);

            LinkField.SetValue(rcd, initialLink);
            em.AddComponent<ProtectedGridComponent>(grid).PreventRCDUse = true;
            Assert.That(Allowed(), Is.False, "Station protection still applies to unowned grids");
            em.RemoveComponent<ProtectedGridComponent>(grid);
            em.AddComponent<ApartmentProtectedGridComponent>(grid);
            Assert.That(Allowed(), Is.False, "Apartment protection still applies to unowned grids");
            em.RemoveComponent<ApartmentProtectedGridComponent>(grid);
            Assert.That(Allowed(), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
