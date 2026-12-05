using System.Numerics;
using Content.Server._DeepLagoon.Mining;
using Content.Shared._DeepLagoon.Mining;
using Content.Shared.Damage;
using Content.Shared.Maps;
using Content.Shared.Interaction;
using Content.Shared.Stacks;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class DrillSiteProtectionTests
{
    [Test]
    public async Task PermanentDrillsKeepTheirFloorAndGridButCanStillTakeDamage()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        EntityUid drill = default, ship = default;
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            map.Grid.Comp.CanSplit = true;
            em.AddComponent<DrillSiteEquipmentProtectionComponent>(map.Grid);
            for (var x = -2; x <= 2; x++) for (var y = -2; y <= 2; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);
            drill = em.SpawnEntity("StationLaserDrill", new EntityCoordinates(map.Grid, new Vector2(.5f)));
            Assert.That(em.HasComponent<FixedDrillComponent>(drill), Is.True);
            Assert.That(map.Grid.Comp.CanSplit, Is.False);
            var tile = maps.GetTileRef(map.Grid.Owner, map.Grid.Comp, Vector2i.Zero);
            Assert.That(em.System<TileSystem>().CanDeconstructTile(tile), Is.False);
            Assert.That(em.System<TileSystem>().DeconstructTile(tile), Is.False);
            var user = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, new Vector2(1.5f, .5f)));
            var floorTiles = em.SpawnEntity("FloorTileItemSteel", new EntityCoordinates(map.Grid, new Vector2(1.5f, .5f)));
            var count = em.GetComponent<StackComponent>(floorTiles).Count;
            var placement = new AfterInteractEvent(user, floorTiles, drill, new EntityCoordinates(map.Grid, new Vector2(.5f)), true);
            em.EventBus.RaiseLocalEvent(floorTiles, placement);
            Assert.That(placement.Handled, Is.True);
            Assert.That(em.GetComponent<StackComponent>(floorTiles).Count, Is.EqualTo(count), "Rejected floor replacement must not consume materials");
            maps.SetTile(map.Grid, Vector2i.Zero, Tile.Empty);
            Assert.That(maps.GetTileRef(map.Grid.Owner, map.Grid.Comp, Vector2i.Zero).Tile, Is.EqualTo(map.Tile.Tile));
            Assert.That(em.GetComponent<TransformComponent>(drill).Anchored, Is.True);
            var removal = new System.Collections.Generic.List<(Vector2i GridIndices, Tile Tile)>();
            for (var x = -2; x <= 2; x++) for (var y = -2; y <= 2; y++) removal.Add((new Vector2i(x, y), Tile.Empty));
            maps.SetTiles(map.Grid, removal);
            maps.SetTile(map.Grid, Vector2i.Zero, Tile.Empty);
            Assert.That(maps.GetTileRef(map.Grid.Owner, map.Grid.Comp, Vector2i.Zero).Tile, Is.EqualTo(map.Tile.Tile),
                "Bulk floor destruction and removal of the last remaining tile must retain the drill's support");
            foreach (var offset in new[] { new Vector2i(1, 0), new(-1, 0), new(0, 1), new(0, -1) })
                maps.SetTile(map.Grid, offset, Tile.Empty);
            var other = maps.CreateGridEntity(map.MapId);
            maps.SetTile(other, Vector2i.Zero, map.Tile.Tile);
            ship = other.Owner;
            em.System<SharedTransformSystem>().Unanchor(drill);
            em.System<SharedTransformSystem>().SetCoordinates(drill, new EntityCoordinates(ship, new Vector2(.5f)));
        });
        await pair.RunTicksSync(5);
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var transform = em.GetComponent<TransformComponent>(drill);
            Assert.That(transform.GridUid, Is.EqualTo(map.Grid.Owner), "Moving a legacy drill must not discard its original site binding");
            Assert.That(transform.Anchored, Is.True);
            Assert.That(em.GetComponent<Robust.Shared.Map.Components.MapGridComponent>(ship).CanSplit, Is.True);
            Assert.That(em.HasComponent<FixedDrillFloorComponent>(ship), Is.False);
            var before = em.GetComponent<DamageableComponent>(drill).TotalDamage;
            var damage = new DamageSpecifier();
            damage.DamageDict.Add("Blunt", 1);
            em.System<DamageableSystem>().TryChangeDamage(drill, damage, ignoreResistances: true);
            Assert.That(em.GetComponent<DamageableComponent>(drill).TotalDamage, Is.GreaterThan(before));
            em.DeleteEntity(drill);
            Assert.That(map.Grid.Comp.CanSplit, Is.True);
            var tile = em.System<SharedMapSystem>().GetTileRef(map.Grid.Owner, map.Grid.Comp, Vector2i.Zero);
            Assert.That(em.System<TileSystem>().CanDeconstructTile(tile), Is.True, "Destroying the drill releases its floor protection");
        });
        await pair.CleanReturnAsync();
    }
}
