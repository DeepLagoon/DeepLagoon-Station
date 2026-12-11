using System.Numerics;
using System.Reflection;
using Content.Server.Power.Components;
using Content.Server.Salvage.Expeditions;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Mono.Ships;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Shuttle;

[TestFixture]
public sealed class UndergroundExpeditionReturnTests
{
    [TestCase("return", true)]
    [TestCase("occupied-origin", true)]
    [TestCase("ordinary-expedition", false)]
    [TestCase("no-origin", false)]
    [TestCase("cooldown", false)]
    [TestCase("unpowered", false)]
    [TestCase("another-map", false)]
    [TestCase("same-map", false)]
    public async Task ConsoleReturnsOnlyToRecordedOrigin(string scenario, bool shouldDepart)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var maps = entities.System<SharedMapSystem>();
            var home = maps.CreateMap(out var homeId);
            var expeditionMap = maps.CreateMap(out var expeditionId);
            var expedition = entities.AddComponent<SalvageExpeditionComponent>(expeditionMap);
            expedition.DispatchedFromOutpost = scenario != "ordinary-expedition";
            var ship = maps.CreateGridEntity(expeditionId);
            var plating = new Tile(pair.Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            // An off-center hull catches an accidental second center-of-mass adjustment.
            maps.SetTile(ship, new Vector2i(12, 4), plating);
            var console = entities.SpawnEntity(null, new EntityCoordinates(ship, new Vector2(12.5f, 4.5f)));
            var consoleComp = entities.AddComponent<ShuttleConsoleComponent>(console);
            entities.AddComponent<FTLDriveComponent>(console);
            var origin = new EntityCoordinates(home, new Vector2(15000f, -7000f));
            var heading = new Angle(1.25);
            if (scenario != "no-origin")
                expedition.ReturnLocations[ship] = (origin, heading);
            if (scenario == "cooldown")
                entities.AddComponent<FTLComponent>(ship).State = FTLState.Cooldown;
            if (scenario == "unpowered")
                entities.AddComponent<ApcPowerReceiverComponent>(console).PowerDisabled = true;

            var shuttles = entities.System<ShuttleSystem>();
            shuttles.TryAddFTLDestination(homeId, true, false, false, out _);
            var targetMap = homeId;
            var target = home;
            if (scenario == "another-map")
            {
                target = maps.CreateMap(out targetMap);
                shuttles.TryAddFTLDestination(targetMap, true, false, false, out _);
            }
            else if (scenario == "same-map")
            {
                target = expeditionMap;
                targetMap = expeditionId;
            }

            // Exercise the common path used by both position and beacon requests.
            var depart = typeof(ShuttleConsoleSystem).GetMethod("ConsoleFTL", BindingFlags.Instance | BindingFlags.NonPublic)!;
            depart.Invoke(entities.System<ShuttleConsoleSystem>(), new object[]
            {
                new Entity<ShuttleConsoleComponent>(console, consoleComp),
                new EntityCoordinates(target, new Vector2(100f, 200f)), Angle.Zero, targetMap,
            });

            if (scenario == "cooldown")
            {
                Assert.That(entities.GetComponent<FTLComponent>(ship).State, Is.EqualTo(FTLState.Cooldown));
            }
            else
            {
                Assert.That(entities.TryGetComponent<FTLComponent>(ship, out var ftl), Is.EqualTo(shouldDepart));
                if (shouldDepart)
                {
                    Assert.Multiple(() =>
                    {
                        Assert.That(ftl.State, Is.EqualTo(FTLState.Starting));
                        Assert.That(ftl.TargetCoordinates, Is.EqualTo(origin));
                        Assert.That(ftl.TargetAngle, Is.EqualTo(heading));
                        Assert.That(ftl.SafeExpeditionReturn, Is.True);
                    });

                    if (scenario == "occupied-origin")
                    {
                        var obstacle = maps.CreateGridEntity(homeId);
                        maps.SetTile(obstacle, Vector2i.Zero, plating);
                        var hullCenter = origin.Position + heading.RotateVec(new Vector2(12.5f, 4.5f));
                        entities.System<SharedTransformSystem>().SetWorldPosition(obstacle, hullCenter - new Vector2(0.5f));
                    }

                    var arrive = typeof(ShuttleSystem).GetMethod("UpdateFTLArriving", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    arrive.Invoke(shuttles, new object[]
                    {
                        new Entity<FTLComponent, ShuttleComponent>(ship, ftl, entities.GetComponent<ShuttleComponent>(ship)),
                    });
                    var transform = entities.GetComponent<TransformComponent>(ship);
                    Assert.That(transform.MapUid, Is.EqualTo(home));
                    Assert.That(entities.System<SharedTransformSystem>().GetWorldRotation(ship), Is.EqualTo(heading));
                    var position = entities.System<SharedTransformSystem>().GetWorldPosition(ship);
                    if (scenario == "occupied-origin")
                        Assert.That(Vector2.Distance(position, origin.Position), Is.InRange(1f, 2000f));
                    else
                        Assert.That(position, Is.EqualTo(origin.Position));
                }
            }
            entities.DeleteEntity(expeditionMap);
        });
        await pair.CleanReturnAsync();
    }
}
