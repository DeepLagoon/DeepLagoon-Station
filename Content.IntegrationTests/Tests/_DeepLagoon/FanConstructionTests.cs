using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Construction;
using Content.Server.Stack;
using Content.Shared.Stacks;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class FanConstructionTests
{
    [TestCase("DLDirectionalFan", "AtmosDeviceFanDirectional", 50)]
    [TestCase("DLOmnidirectionalFan", "AtmosDeviceFanTiny", 100)]
    public async Task MenuConstructionRequiresAndConsumesTheAgreedGoldBars(string recipe, string product, int cost)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        EntityUid actor = default, gold = default;
        EntityCoordinates location = default;
        Task<bool> attempt = null;
        await pair.Server.WaitPost(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            var grid = map.GridCoords.EntityId;
            var gridComponent = em.GetComponent<MapGridComponent>(grid);
            maps.SetTile(grid, gridComponent, new Vector2i(1, 0), maps.GetTileRef(grid, gridComponent, Vector2i.Zero).Tile);
            actor = em.SpawnEntity("MobHuman", map.GridCoords);
            gold = em.SpawnEntity("IngotGold", map.GridCoords);
            em.System<StackSystem>().SetCount(gold, cost - 1);
            location = new EntityCoordinates(map.GridCoords.EntityId, map.GridCoords.Position + Vector2.UnitX);
            attempt = em.System<ConstructionSystem>().TryStartStructureConstruction(actor, recipe, location, Angle.FromDegrees(90));
        });
        await pair.RunTicksSync(3);
        Assert.That(await attempt, Is.False, "Insufficient gold must not construct a fan");
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            Assert.That(em.GetComponent<StackComponent>(gold).Count, Is.EqualTo(cost - 1));
            Assert.That(em.EntityQuery<MetaDataComponent>().Any(m => m.EntityPrototype?.ID == product), Is.False);
            em.System<StackSystem>().SetCount(gold, 100);
            attempt = em.System<ConstructionSystem>().TryStartStructureConstruction(actor, recipe, location, Angle.FromDegrees(90));
        });
        await pair.RunTicksSync(210);
        Assert.That(await attempt, Is.True);
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var fans = em.EntityQuery<MetaDataComponent>().Where(m => m.EntityPrototype?.ID == product).ToArray();
            Assert.That(fans, Has.Length.EqualTo(1));
            Assert.That(em.GetComponent<TransformComponent>(fans[0].Owner).Anchored, Is.True);
            Assert.That(em.GetComponent<TransformComponent>(fans[0].Owner).LocalRotation,
                Is.EqualTo(Angle.FromDegrees(product == "AtmosDeviceFanDirectional" ? 90 : 0)));
            Assert.That(em.EntityExists(gold) ? em.GetComponent<StackComponent>(gold).Count : 0, Is.EqualTo(100 - cost));
        });
        await pair.CleanReturnAsync();
    }
}
