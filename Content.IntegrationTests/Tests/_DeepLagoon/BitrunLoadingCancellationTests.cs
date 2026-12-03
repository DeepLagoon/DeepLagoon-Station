using System.Collections;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Server._DeepLagoon.Bitrunning;
using Content.Server.Mind;
using Content.Server.Power.Components;
using Content.Shared._DeepLagoon.Bitrunning;
using Content.Shared.DragDrop;
using Content.Shared.Movement.Events;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class BitrunLoadingCancellationTests
{
    [TestCase(true, false, false)]
    [TestCase(false, false, false)]
    [TestCase(false, true, false)]
    [TestCase(true, false, true)]
    [TestCase(false, false, true)]
    [TestCase(false, true, true)]
    public async Task CancellingPartialDomainReturnsTheBodyAndDoesNotSpendCredits(bool deleteServer, bool leavePod, bool pvs)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Destructive = true });
        var outside = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var player = pair.Server.PlayerMan.Sessions.Single();
        var bitrun = entities.System<BitrunSystem>();
        EntityUid body = default, server = default, console = default, pod = default;
        EntityUid staging = default;
        EntityUid[] allocated = [];
        BitrunSessionEntry entry = null!;

        await pair.Server.WaitAssertion(() =>
        {
            pair.Server.CfgMan.SetCVar(Robust.Shared.CVars.NetPVS, pvs);
            var maps = entities.System<SharedMapSystem>();
            var floor = new Tile(pair.Server.ResolveDependency<ITileDefinitionManager>()["FloorSteel"].TileId);
            maps.SetTiles(outside.Grid, outside.Grid.Comp, Enumerable.Range(-2, 7)
                .SelectMany(x => Enumerable.Range(-2, 7).Select(y => (new Vector2i(x, y), floor))).ToList());
            var origin = outside.GridCoords.Offset(new Vector2(.5f));
            body = entities.SpawnEntity("MobHuman", origin.Offset(-Vector2.UnitX));
            server = SpawnOnline("BitrunQuantumServer", origin.Offset(Vector2.UnitX));
            console = SpawnOnline("BitrunQuantumConsole", origin);
            pod = SpawnOnline("BitrunNetpod", origin.Offset(new Vector2(-1, 1)));
            var receiver = SpawnOnline("ResearchAndDevelopmentServer", origin.Offset(new Vector2(2, 0)));
            entities.GetComponent<BitrunServerComponent>(server).Credits = 3;
            var minds = entities.System<MindSystem>();
            minds.TransferTo(minds.GetOrCreateMind(player.UserId).Owner, body);
            Send(console, new BitrunUiMessage(BitrunUiAction.BindResearch, target: entities.GetNetEntity(receiver)));
            StartAndEnter();
        });

        await BitrunTestWait.Until(pair, () => PendingLoad() is { } work && work.Load.Entities.Count > 200 && !work.Load.Completed,
            "The large domain did not reach partial allocation.");
        await pair.Server.WaitAssertion(() =>
        {
            var work = PendingLoad()!.Value;
            staging = work.Map;
            allocated = work.Load.Entities.ToArray();
            Assert.That(player.AttachedEntity, Is.EqualTo(body), "The real mind must stay in the pod during preparation.");
            Assert.That(entities.System<SharedMapSystem>().IsPaused(entities.GetComponent<MapComponent>(staging).MapId), Is.True);
            Assert.That(entities.GetComponent<BitrunServerComponent>(server).Credits, Is.EqualTo(3));
            if (deleteServer) entities.DeleteEntity(server);
            else if (leavePod)
            {
                var movement = new ContainerRelayMovementEntityEvent(body);
                entities.EventBus.RaiseLocalEvent(pod, ref movement);
            }
            else Send(console, new BitrunUiMessage(BitrunUiAction.Stop, session: entry.Id));
        });
        await BitrunTestWait.Until(pair, () => !entities.EntityExists(staging) && allocated.All(uid => !entities.EntityExists(uid)),
            "A cancelled domain retained its map or partially allocated entities.");
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(player.AttachedEntity, Is.EqualTo(body));
            Assert.That(entities.GetComponent<TransformComponent>(body).ParentUid, Is.EqualTo(outside.Grid.Owner));
            if (!deleteServer)
            {
                Assert.That(entities.GetComponent<BitrunServerComponent>(server).Credits, Is.EqualTo(3));
                StartAndEnter(createLobby: !leavePod);
            }
        });
        if (!deleteServer)
        {
            await BitrunTestWait.Avatar(pair, player, body);
            await pair.Server.WaitAssertion(() =>
            {
                Assert.That(entities.HasComponent<BitrunAvatarComponent>(player.AttachedEntity!.Value), Is.True);
                Assert.That(entities.EntityExists(body), Is.True);
                var domain = pair.Server.ResolveDependency<IPrototypeManager>().Index<BitrunDomainPrototype>("ancient_milsim");
                Assert.That(entities.GetComponent<BitrunServerComponent>(server).Credits, Is.EqualTo(3 - BitrunSystem.DomainCost(domain)));
                entities.EventBus.RaiseLocalEvent(player.AttachedEntity.Value, new BitrunDisconnectEvent());
                Assert.That(player.AttachedEntity, Is.EqualTo(body));
            });
        }
        await pair.Server.WaitAssertion(() => pair.Server.PlayerMan.SetAttachedEntity(player, null));
        await pair.CleanReturnAsync();

        EntityUid SpawnOnline(string prototype, EntityCoordinates coordinates)
        {
            var uid = entities.SpawnEntity(prototype, coordinates);
            if (entities.HasComponent<ApcPowerReceiverComponent>(uid)) entities.RemoveComponent<ApcPowerReceiverComponent>(uid);
            return uid;
        }

        void Send(EntityUid device, BitrunUiMessage message)
        {
            message.Actor = body;
            message.UiKey = BitrunUiKey.Key;
            entities.EventBus.RaiseLocalEvent(device, message);
        }

        void StartAndEnter(bool createLobby = true)
        {
            if (createLobby) Send(console, new BitrunUiMessage(BitrunUiAction.Start, "ancient_milsim"));
            entities.EventBus.RaiseLocalEvent(console, new BoundUIOpenedEvent(BitrunUiKey.Key, console, body));
            Assert.That(entities.System<SharedUserInterfaceSystem>().TryGetUiState<BitrunUiState>(console, BitrunUiKey.Key, out var state), Is.True);
            entry = state!.Sessions.Single();
            var drop = new DragDropTargetEvent(body, body);
            entities.EventBus.RaiseLocalEvent(pod, ref drop);
            Send(pod, new BitrunUiMessage(BitrunUiAction.Enter, target: entry.Server, side: BitrunSide.Attackers, session: entry.Id));
        }

        (EntityUid Map, MapLoaderSystem.IncrementalGridLoad Load)? PendingLoad()
        {
            var pending = (IDictionary) typeof(BitrunSystem).GetField("_runLoads", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(bitrun)!;
            if (!pending.Contains(server)) return null;
            var work = pending[server]!;
            return ((EntityUid) work.GetType().GetField("Map")!.GetValue(work)!,
                (MapLoaderSystem.IncrementalGridLoad) work.GetType().GetField("Load")!.GetValue(work)!);
        }
    }
}
