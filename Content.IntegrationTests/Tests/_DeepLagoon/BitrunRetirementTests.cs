#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.Bitrunning;
using Content.Server._DeepLagoon.Cleanup;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._NF.Bank;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Mind.Components;
using Robust.Shared.Player;
using Content.Server._DeepLagoon.Mapping;
using Content.Server._DeepLagoon.Performance;
using Content.Server.GameTicking;
using Content.Server.Ghost;
using Content.Server.Ghost.Roles.Components;
using Content.Server.Mind;
using Content.Server.Power.Components;
using Content.Shared._DeepLagoon.Bitrunning;
using Content.Shared._DeepLagoon.Mapping;
using Content.Shared.CCVar;
using Content.Shared.Emag.Systems;
using Content.Shared.Interaction;
using Content.Shared.Follower;
using Content.Shared.Follower.Components;
using Content.Shared.Ghost;
using Content.Shared.Mind;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class BitrunRetirementTests
{
    [Test]
    public async Task RepeatedDomainsReleaseTemporaryRolesAndWaitForVisitorsAndCargo()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var outside = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        await server.WaitAssertion(() => server.CfgMan.SetCVar(CCVars.ConsoleLoginLocal, false));
        var users = await server.AddDummySessions(7);
        foreach (var user in users)
            await PoolManager.WaitUntil(server, () => user.Status == SessionStatus.InGame, 600);

        var bank = entities.System<BankSystem>();
        var accounts = new Dictionary<int, (Guid User, int Slot, int Profile, long Balance)>();
        var minds = entities.System<MindSystem>();
        var ghosts = entities.System<GhostSystem>();
        var transforms = entities.System<SharedTransformSystem>();
        var retirement = entities.System<StagedMapDeletionSystem>();
        var bodies = new EntityUid[users.Length];
        var original = new EntityUid[users.Length];
        var origin = outside.GridCoords.Offset(new Vector2(0.5f));
        EntityUid console = default, pod = default, inspector = default, uploaded = default;
        var maps = new List<EntityUid>();
        var cargo = new List<EntityUid>();
        var temporary = new List<EntityUid>();
        var roleEntities = new List<EntityUid>();
        var guests = new List<EntityUid>();
        var completed = 0L;

        await server.WaitAssertion(() =>
        {
            completed = Metrics().Completed;
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()["FloorSteel"].TileId);
            entities.System<SharedMapSystem>().SetTiles(outside.Grid, outside.Grid.Comp, Enumerable.Range(-2, 8)
                .SelectMany(x => Enumerable.Range(-2, 6).Select(y => (new Vector2i(x, y), floor))).ToList());
            var environment = entities.EnsureComponent<GridEnvironmentComponent>(outside.Grid);
            environment.SafeAtmosphere = true;
            environment.ForceGravity = true;
            entities.System<GridEnvironmentSystem>().RefreshGrid(outside.Grid, environment);

            for (var i = 0; i < users.Length; i++)
            {
                bodies[i] = entities.SpawnEntity("MobHuman", origin.Offset(new Vector2(i - 1, -1)));
                // MobHuman alone does not include the account device added by StationSpawningSystem.
                entities.EnsureComponent<BankAccountComponent>(bodies[i]);
                original[i] = minds.GetOrCreateMind(users[i].UserId).Owner;
                minds.TransferTo(original[i], bodies[i]);
            }
            console = SpawnOnline("BitrunQuantumConsole", Vector2.Zero);
            var machine = SpawnOnline("BitrunQuantumServer", Vector2.UnitX);
            SpawnOnline("BitrunByteforge", new Vector2(1, 1));
            var emag = entities.SpawnEntity("Emag", origin);
            Assert.That(entities.System<EmagSystem>().TryEmagEffect((emag, null), bodies[0], machine), Is.True);
            accounts[1] = Account(1);
            accounts[2] = Account(2);
            pod = SpawnOnline("BitrunNetpod", new Vector2(-1, 1));
            var receiver = SpawnOnline("ResearchAndDevelopmentServer", new Vector2(2, 0));
            transforms.SetCoordinates(bodies[0], origin.Offset(-Vector2.UnitX));
            Send(console, new BitrunUiMessage(BitrunUiAction.BindResearch, target: entities.GetNetEntity(receiver)));
        });

        // Keep earlier domains queued with a guarded, non-virtual item until all three runs finish.
        foreach (var domain in new[] { "breeze_bay", "beach_bar", "breeze_bay" })
        {
            Guid session = default;
            EntityUid avatar = default, watcher = default;
            await server.WaitAssertion(() =>
            {
                transforms.SetCoordinates(bodies[0], origin.Offset(-Vector2.UnitX));
                Send(console, new BitrunUiMessage(BitrunUiAction.Start, domain));
                entities.EventBus.RaiseLocalEvent(pod, new BoundUIOpenedEvent(BitrunUiKey.Key, pod, bodies[0]));
                Assert.That(entities.System<SharedUserInterfaceSystem>()
                    .TryGetUiState<BitrunUiState>(pod, BitrunUiKey.Key, out var state), Is.True);
                var match = state!.Sessions.Single();
                session = match.Id;
                Send(pod, new BitrunUiMessage(BitrunUiAction.Enter, target: match.Server,
                    side: BitrunSide.Attackers, session: session));
            });

            await BitrunTestWait.Avatar(pair, users[0], bodies[0]);
            await server.WaitAssertion(() =>
            {
                avatar = users[0].AttachedEntity!.Value;
                var position = Transform(avatar).Coordinates;
                var map = Transform(avatar).MapUid!.Value;
                maps.Add(map);
                Assert.That(retirement.IsPending(map), Is.False);
                TakeRole(1, "BitrunSourceObjEffectMobSpawnGhostRoleHumanVirtualDomainPirate", position);
                TakeRole(2, "BitrunGhostCyberPolice", position);
                if (maps.Count == 1)
                {
                    TakeRole(6, "BitrunGhostCyberPolice", position);
                    var glitch = users[6].AttachedEntity!.Value;
                    var goals = entities.AllEntityQueryEnumerator<BitrunCacheGoalComponent, TransformComponent>();
                    while (goals.MoveNext(out var goal, out _, out var goalTransform))
                    {
                        if (goalTransform.MapUid != map)
                            continue;
                        transforms.SetCoordinates(glitch, goalTransform.Coordinates);
                        entities.EventBus.RaiseLocalEvent(goal, new InteractHandEvent(glitch, goal));
                        break;
                    }
                    uploaded = users[6].AttachedEntity!.Value;
                    Assert.That(uploaded, Is.Not.EqualTo(glitch));
                    Assert.That(Transform(uploaded).MapUid, Is.EqualTo(outside.MapUid));
                    Assert.That(entities.HasComponent<BitrunTemporaryRoleComponent>(uploaded), Is.False);
                    Assert.That(entities.HasComponent<BitrunGlitchComponent>(uploaded), Is.False);
                    Assert.That(bank.TryGetCharacter(users[6], out _, out _, out _), Is.True);
                }
                watcher = Observe(3, position);
                entities.System<FollowerSystem>().StartFollowingEntity(watcher, avatar);

                var item = entities.SpawnEntity("Crowbar", origin);
                cargo.Add(item);
                transforms.SetCoordinates(item, position);
                entities.AddComponent<CargoProtectionComponent>(item);
                Assert.That(entities.HasComponent<BitrunVirtualEntityComponent>(item), Is.False);
                if (maps.Count == 3)
                {
                    inspector = entities.SpawnEntity(GameTicker.AdminObserverPrototypeName, origin);
                    minds.TransferTo(original[4], inspector);
                    transforms.SetCoordinates(inspector, position);
                    transforms.SetCoordinates(bodies[5], position);
                }
            });
            await pair.RunTicksSync(5);

            await server.WaitAssertion(() =>
            {
                Assert.That(retirement.IsPending(maps[^1]), Is.False);
                if (maps.Count == 2)
                {
                    entities.System<MobStateSystem>().ChangeMobState(guests[^2], MobState.Dead);
                    Assert.That(users[1].AttachedEntity, Is.EqualTo(bodies[1]));
                }
                entities.EventBus.RaiseLocalEvent(avatar, new BitrunDisconnectEvent());
                Assert.That(users[0].AttachedEntity, Is.EqualTo(bodies[0]));
                transforms.SetCoordinates(bodies[0], origin.Offset(-Vector2.UnitX));
                Send(console, new BitrunUiMessage(BitrunUiAction.Stop, session: session));

                Assert.That(retirement.IsPending(maps[^1]), Is.True);
                if (maps.Count == 3)
                {
                    // This guest started as a full observer. There is no owned body to reattach.
                    var returned = users[2].AttachedEntity!.Value;
                    Assert.That(entities.HasComponent<GhostComponent>(returned), Is.True);
                    Assert.That(Transform(returned).MapUid, Is.EqualTo(outside.MapUid));
                    Assert.That(minds.GetMind(users[2].UserId), Is.EqualTo(original[2]));
                    minds.TransferTo(original[2], bodies[2]);
                }
                for (var i = 0; i <= 2; i++)
                {
                    Assert.That(users[i].AttachedEntity, Is.EqualTo(bodies[i]));
                    Assert.That(minds.GetMind(users[i].UserId), Is.EqualTo(original[i]));
                }
                Assert.That(Account(1), Is.EqualTo(accounts[1]));
                Assert.That(Account(2), Is.EqualTo(accounts[2]));
                Assert.That(users[3].AttachedEntity, Is.EqualTo(watcher));
                Assert.That(Transform(watcher).MapUid, Is.EqualTo(outside.MapUid));
                Assert.That(entities.GetComponent<GhostComponent>(watcher).CanReturnToBody, Is.True);
                Assert.That(entities.HasComponent<FollowerComponent>(watcher), Is.False);
                minds.UnVisit(original[3]);
                Assert.That(users[3].AttachedEntity, Is.EqualTo(bodies[3]));
                if (maps.Count == 3)
                {
                    Assert.That(Transform(inspector).MapUid, Is.EqualTo(maps[^1]));
                    Assert.That(users[4].AttachedEntity, Is.EqualTo(inspector));
                    Assert.That(Transform(bodies[5]).MapUid, Is.EqualTo(maps[^1]));
                    Assert.That(users[5].AttachedEntity, Is.EqualTo(bodies[5]));
                }
            });

            await BitrunTestWait.Until(pair, () => Metrics().Deferred == maps.Count &&
                temporary.All(uid => !entities.EntityExists(uid)) && roleEntities.All(uid => !entities.EntityExists(uid)),
                "Temporary role minds must retire independently of the protected map.");
        }

        await server.WaitAssertion(() =>
        {
            for (var i = 0; i < maps.Count; i++)
            {
                Assert.That(Transform(cargo[i]).MapUid, Is.EqualTo(maps[i]));
                transforms.SetCoordinates(cargo[i], origin);
                entities.RemoveComponent<CargoProtectionComponent>(cargo[i]);
            }
        });
        await pair.RunTicksSync(3 * server.Timing.TickRate + 1);
        await server.WaitAssertion(() =>
        {
            foreach (var map in maps.Take(2))
            {
                if (entities.EntityExists(map) && retirement.IsRetirementProtected(map))
                    Assert.Fail(DescribeBlockers(map));
            }
        });
        await BitrunTestWait.Until(pair, () => !entities.EntityExists(maps[0]) && !entities.EntityExists(maps[1]),
            "Releasing cargo did not unblock earlier domains.");
        await server.WaitAssertion(() =>
        {
            Assert.That(retirement.IsPending(maps[2]), Is.True);
            Assert.That(Transform(inspector).MapUid, Is.EqualTo(maps[2]));
            Assert.That(Transform(bodies[5]).MapUid, Is.EqualTo(maps[2]));
            transforms.SetCoordinates(inspector, origin);
            transforms.SetCoordinates(bodies[5], origin);
        });
        await BitrunTestWait.Until(pair, () => !entities.EntityExists(maps[2]) && Metrics().Pending == 0,
            "The domain should retire automatically once the last real visitors leave.");
        await server.WaitAssertion(() =>
        {
            Assert.That(Metrics().Completed - completed, Is.EqualTo(maps.Count));
            Assert.That(users[6].AttachedEntity, Is.EqualTo(uploaded));
            Assert.That(Transform(uploaded).MapUid, Is.EqualTo(outside.MapUid));
            Assert.That(bank.TryBankDeposit(bodies[1], 100), Is.True);
            Assert.That(Account(1).Balance, Is.EqualTo(accounts[1].Balance + 100));
            Assert.That(guests.All(uid => !entities.EntityExists(uid)), Is.True);
            Assert.That(cargo.All(item => Transform(item).MapUid == outside.MapUid), Is.True);
            Assert.That(bodies.All(body => Transform(body).MapUid == outside.MapUid), Is.True);
            Assert.That(users[4].AttachedEntity, Is.EqualTo(inspector));
            Assert.That(users[5].AttachedEntity, Is.EqualTo(bodies[5]));
        });
        await server.RemoveAllDummySessions();
        await pair.CleanReturnAsync();

        EntityUid SpawnOnline(string prototype, Vector2 offset)
        {
            var uid = entities.SpawnEntity(prototype, origin.Offset(offset));
            if (entities.HasComponent<ApcPowerReceiverComponent>(uid))
                entities.RemoveComponent<ApcPowerReceiverComponent>(uid);
            return uid;
        }

        void Send(EntityUid device, BitrunUiMessage message)
        {
            message.Actor = bodies[0];
            message.UiKey = BitrunUiKey.Key;
            entities.EventBus.RaiseLocalEvent(device, message);
        }

        EntityUid Observe(int i, EntityCoordinates position) =>
            ghosts.SpawnGhost((original[i], entities.GetComponent<MindComponent>(original[i])),
                position, canReturn: true)!.Value;

        void TakeRole(int i, string prototype, EntityCoordinates position)
        {
            if (i == 2 && maps.Count == 3)
            {
                var ghost = ghosts.SpawnGhost((original[i], entities.GetComponent<MindComponent>(original[i])),
                    position, canReturn: false);
                Assert.That(ghost, Is.Not.Null);
                Assert.That(users[i].AttachedEntity, Is.EqualTo(ghost));
            }
            else
                Observe(i, origin);

            var spawner = entities.SpawnEntity(prototype, position);
            var take = new TakeGhostRoleEvent(users[i]);
            entities.EventBus.RaiseLocalEvent(spawner, ref take);
            Assert.That(take.TookRole, Is.True);
            var body = users[i].AttachedEntity!.Value;
            var role = entities.GetComponent<BitrunTemporaryRoleComponent>(body);
            Assert.That(role.PreviousMind, Is.EqualTo(original[i]));
            Assert.That(role.TemporaryMind, Is.Not.Null);
            var mind = role.TemporaryMind!.Value;
            Assert.That(bank.TryGetCharacter(users[i], out _, out _, out _), Is.False);
            Assert.That(bank.TryGetBalance(users[i], out _), Is.False);
            Assert.That(bank.TryBankDeposit(body, 100), Is.False);
            Assert.That(entities.HasComponent<BankCharacterComponent>(mind), Is.False);
            Assert.That(entities.HasComponent<BankCharacterComponent>(body), Is.False);
            Assert.That(entities.HasComponent<RecoveryBodyComponent>(body), Is.False);
            guests.Add(body);
            if (i == 6)
                return; // Materialization moves this mind and its roles to a new, real body.
            temporary.Add(mind);
            roleEntities.AddRange(entities.GetComponent<MindComponent>(mind).MindRoles);
        }

        (Guid User, int Slot, int Profile, long Balance) Account(int i)
        {
            Assert.That(bank.TryGetBalance(users[i], out var balance), Is.True);
            var account = entities.GetComponent<BankCharacterComponent>(bodies[i]);
            var recovery = entities.GetComponent<RecoveryBodyComponent>(bodies[i]);
            Assert.That((recovery.User, recovery.Slot, recovery.Profile),
                Is.EqualTo((account.User, account.Slot, account.Profile)));
            return (account.User, account.Slot, account.Profile, balance);
        }

        string DescribeBlockers(EntityUid map)
        {
            var reasons = new List<string> { $"Map {map}, {Metrics()}, tick {server.Timing.CurTick}" };
            var local = new Dictionary<NetEntity, EntityUid>();
            var query = entities.AllEntityQueryEnumerator<TransformComponent>();
            while (query.MoveNext(out var uid, out var transform))
            {
                if (transform.MapUid != map)
                    continue;
                local[entities.GetNetEntity(uid)] = uid;
                if (entities.HasComponent<ActorComponent>(uid) ||
                    entities.HasComponent<BankCharacterComponent>(uid) ||
                    entities.HasComponent<RecoveryBodyComponent>(uid) ||
                    entities.HasComponent<CargoProtectionComponent>(uid) ||
                    entities.HasComponent<ShipOwnershipComponent>(uid) ||
                    entities.TryGetComponent<MindContainerComponent>(uid, out var container) && container.HasMind)
                {
                    reasons.Add($"{Name(uid)} actor={entities.HasComponent<ActorComponent>(uid)} " +
                        $"bank={entities.HasComponent<BankCharacterComponent>(uid)} recovery={entities.HasComponent<RecoveryBodyComponent>(uid)} " +
                        $"cargo={entities.HasComponent<CargoProtectionComponent>(uid)} ship={entities.HasComponent<ShipOwnershipComponent>(uid)}");
                }
            }

            var mindsQuery = entities.AllEntityQueryEnumerator<MindComponent>();
            while (mindsQuery.MoveNext(out var id, out var mind))
            {
                Reference(mind.OwnedEntity, "owned");
                Reference(mind.VisitingEntity, "visiting");
                Reference(mind.LastMob, "last");
                if (mind.OriginalOwnedEntity is { } net && local.TryGetValue(net, out var body))
                    Reference(body, "original");

                void Reference(EntityUid? uid, string field)
                {
                    if (uid is { } entity && entities.EntityExists(entity) && Transform(entity).MapUid == map)
                        reasons.Add($"mind {id} {field} {Name(entity)}, hasUser={mind.UserId != null}");
                }
            }
            return string.Join(" | ", reasons);

            string Name(EntityUid id) => $"{id} {entities.GetComponent<MetaDataComponent>(id).EntityPrototype?.ID}";
        }

        TransformComponent Transform(EntityUid uid) => entities.GetComponent<TransformComponent>(uid);
        RetirementSourceSnapshot Metrics() => retirement.GetSourceMetrics()[(int)RetirementSource.Bitrunning];
    }
}
