using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.Voyages;
using Content.Shared._DeepLagoon.SpaceEnvironment;
using Content.Server.Shuttles.Systems;
using Content.Server.GameTicking;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Content.Shared.Shuttles.Components;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class SectorPlanetMarkerTests
{
    [Test]
    public async Task FtlArrivalPreservesNavigationMarkerWhileClearingLooseObjects()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        EntityUid marker = default, loose = default;
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var system = em.System<SectorExpeditionSystem>();
            var orbitType = typeof(SectorExpeditionSystem).GetNestedType("Orbit", BindingFlags.NonPublic)!;
            var orbit = Activator.CreateInstance(orbitType, true)!;
            orbitType.GetField("Map", flags)!.SetValue(orbit, map.MapUid);
            orbitType.GetField("Sector", flags)!.SetValue(orbit, "sector-0-11");
            marker = (EntityUid)typeof(SectorExpeditionSystem).GetMethod("PlanetMarker", flags)!
                .Invoke(system, new object[] { orbit, 0 })!;
            var position = em.GetComponent<TransformComponent>(marker).LocalPosition;
            var maps = em.System<SharedMapSystem>();
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++) maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);
            em.System<SharedTransformSystem>().SetCoordinates(map.Grid,
                new EntityCoordinates(map.MapUid, position - new System.Numerics.Vector2(.5f, .5f)));
            loose = em.SpawnEntity(null, new EntityCoordinates(map.MapUid, position));
            var transform = em.GetComponent<TransformComponent>(loose);
            transform.GridTraversal = false;
            em.System<SharedTransformSystem>().SetParent(loose, map.MapUid);
            Assert.That(map.MapId, Is.Not.EqualTo(em.System<GameTicker>().DefaultMap),
                "FTL flattening is disabled on the home map; exercise an expedition map.");
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            Assert.That(em.GetComponent<TransformComponent>(marker).ParentUid, Is.EqualTo(map.MapUid));
            Assert.That(em.GetComponent<TransformComponent>(loose).ParentUid, Is.EqualTo(map.MapUid));
            Assert.That(em.GetComponent<FixturesComponent>(map.Grid).Fixtures.Count, Is.Positive);
            em.System<ShuttleSystem>().Smimsh(map.Grid);
        });
        await pair.RunTicksSync(2);
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            Assert.That(em.EntityExists(loose), Is.False, "The real FTL arrival pipeline must clear unprotected objects under the hull.");
            Assert.That(em.EntityExists(marker), Is.True, "FTL arrival must preserve the sector's navigation marker.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LostPlanetMarkerIsRecreatedOnceAtItsOriginalNavigationPosition()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var system = em.System<SectorExpeditionSystem>();
            var orbitType = typeof(SectorExpeditionSystem).GetNestedType("Orbit", BindingFlags.NonPublic)!;
            var orbit = Activator.CreateInstance(orbitType, true)!;
            orbitType.GetField("Map", flags)!.SetValue(orbit, map.MapUid);
            orbitType.GetField("Sector", flags)!.SetValue(orbit, "sector-0-11");
            var markers = (Dictionary<int, EntityUid>)orbitType.GetField("Markers", flags)!.GetValue(orbit)!;
            var method = typeof(SectorExpeditionSystem).GetMethod("PlanetMarker", flags)!;
            EntityUid Resolve() => (EntityUid)method.Invoke(system, new object[] { orbit, 0 })!;
            var initial = Resolve();
            Assert.That(em.HasComponent<FTLSmashImmuneComponent>(initial), Is.True);
            Assert.That(Resolve(), Is.EqualTo(initial));
            var originalPosition = em.GetComponent<TransformComponent>(initial).LocalPosition;
            var originalName = em.GetComponent<MetaDataComponent>(initial).EntityName;
            em.DeleteEntity(initial);
            var replacement = Resolve();
            Assert.That(replacement, Is.Not.EqualTo(initial));
            Assert.That(markers[0], Is.EqualTo(replacement));
            Assert.That(em.HasComponent<SectorLandmarkComponent>(replacement), Is.True);
            Assert.That(em.HasComponent<FTLSmashImmuneComponent>(replacement), Is.True);
            var transform = em.GetComponent<TransformComponent>(replacement);
            Assert.That(transform.ParentUid, Is.EqualTo(map.MapUid));
            Assert.That(transform.LocalPosition, Is.EqualTo(originalPosition));
            Assert.That(transform.GridTraversal, Is.False);
            Assert.That(em.GetComponent<MetaDataComponent>(replacement).EntityName, Is.EqualTo(originalName));
            Assert.That(Resolve(), Is.EqualTo(replacement));
        });
        await pair.CleanReturnAsync();
    }
}
