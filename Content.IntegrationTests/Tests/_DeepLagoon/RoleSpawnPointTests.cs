using System;
using System.Numerics;
using System.Reflection;
using Content.Server.GameTicking;
using Content.Server.Spawners.Components;
using Content.Server.Station.Systems;
using Content.Server.Station.Components;
using Content.Shared.Containers;
using Content.Shared.Preferences;
using Content.Shared.Station.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class RoleSpawnPointTests
{
    [Test]
    public async Task FugitiveUsesOwnOrCommonPointAndNeverTheGodfathersRoomOrContainer()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var maps = em.System<SharedMapSystem>();
            for (var x = 0; x < 12; x++) maps.SetTile(map.Grid, new Vector2i(x, 0), map.Tile.Tile);
            var station = em.SpawnEntity(null, MapCoordinates.Nullspace);
            em.AddComponent<StationDataComponent>(station);
            em.AddComponent<StationSpawningComponent>(station);
            em.System<StationSystem>().AddGridToStation(station, map.Grid);
            EntityCoordinates At(int x) => new(map.Grid, new Vector2(x + .5f, .5f));
            var own = em.SpawnEntity("SpawnPointFugitive", At(1));
            em.SpawnEntity("SpawnPointGodfather", At(5));
            em.SpawnEntity("SpawnPointObserver", At(8));
            var pod = em.SpawnEntity(null, At(7));
            em.System<SharedContainerSystem>().EnsureContainer<ContainerSlot>(pod, "test-spawn");
            var container = em.AddComponent<ContainerSpawnPointComponent>(pod);
#pragma warning disable RA0002 // Configure the foreign role's container as a real competing latejoin point.
            container.ContainerId = "test-spawn";
            container.SpawnType = SpawnPointType.LateJoin;
            container.Job = "Godfather";
#pragma warning restore RA0002
            var ticker = em.System<GameTicker>();
            var runLevel = typeof(GameTicker).GetField("_runLevel", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var original = runLevel.GetValue(ticker);
            try
            {
                runLevel.SetValue(ticker, GameRunLevel.InRound);
                for (var i = 0; i < 8; i++) Spawn(At(1));
                Spawn(At(1), cryo: true);
                var common = em.SpawnEntity("SpawnPointLatejoin", At(3));
                Spawn(At(1), SpawnPointType.Job);
                Spawn(At(3));
                em.DeleteEntity(own);
                Spawn(At(3), SpawnPointType.Job);
                em.DeleteEntity(common);
                Spawn(null, SpawnPointType.Job);
            }
            finally { runLevel.SetValue(ticker, original); }

            void Spawn(EntityCoordinates? expected, SpawnPointType type = SpawnPointType.Unset, bool cryo = false)
            {
                var profile = new HumanoidCharacterProfile().WithName("Spawn test");
                if (cryo) profile = profile.WithSpawnPriorityPreference(SpawnPriorityPreference.Cryosleep);
                var mob = em.System<StationSpawningSystem>().SpawnPlayerCharacterOnStation(station, "Fugitive", profile, spawnPointType: type);
                if (expected is not { } position)
                {
                    Assert.That(mob, Is.Null, "A missing safe point must leave spawning to the lobby error path");
                    return;
                }
                Assert.That(mob, Is.Not.Null);
                var transform = em.GetComponent<TransformComponent>(mob.Value);
                Assert.That(transform.GridUid, Is.EqualTo(map.Grid.Owner));
                Assert.That(transform.ParentUid, Is.Not.EqualTo(pod));
                Assert.That(Vector2.Distance(transform.LocalPosition, position.Position), Is.LessThan(.01f));
                em.DeleteEntity(mob.Value);
            }
        });
        await pair.CleanReturnAsync();
    }
}
