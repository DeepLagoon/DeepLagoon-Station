using System.Collections;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client._DeepLagoon.Music;
using Content.Server.Mind;
using Content.Server.Ghost;
using Content.Server._NF.CryoSleep;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._DeepLagoon.Music;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Content.Server._DeepLagoon.Music;
using Robust.Shared.Audio.Components;
using static Content.Shared._NF.CryoSleep.SharedCryoSleepSystem;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class IncomingCompatibilityTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Test]
    public async Task StreamedMusicCanSeekPauseAndResumeWithoutAResourceFile()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var wav = MusicTranscoder.WrapWav(new byte[160000], 8000, 1);
        await pair.Client.WaitAssertion(() =>
        {
            var audio = pair.Client.System<MusicAudioSystem>();
            audio.Prepare("global", "stream", 0, 10, 0, 0.5f);
            audio.Begin("global", "stream");
            audio.Append("global", "stream", wav, wav.Length);
            Assert.That(audio.Complete("global", "stream"), Is.True);
            audio.Play("global", 0, "stream");
            Assert.That(audio.StatusOf("global"), Is.EqualTo(MusicPlaybackStatus.Playing));
            audio.Seek("global", 2.5f);
            Assert.That(audio.PositionOf("global"), Is.EqualTo(2.5f).Within(0.01));
            audio.Pause("global");
            Assert.That(audio.StatusOf("global"), Is.EqualTo(MusicPlaybackStatus.Paused));
        });
        await pair.Client.WaitRunTicks(5);
        await pair.Client.WaitAssertion(() =>
        {
            var audio = pair.Client.System<MusicAudioSystem>();
            Assert.That(audio.PositionOf("global"), Is.EqualTo(2.5f).Within(0.01));
            audio.Play("global", 2.5f, "stream");
            Assert.That(audio.StatusOf("global"), Is.EqualTo(MusicPlaybackStatus.Playing));
            var channels = (IDictionary)typeof(MusicAudioSystem).GetField("_channels", Private)!.GetValue(audio)!;
            var state = channels["global"]!;
            var playing = (EntityUid)state.GetType().GetField("Playing")!.GetValue(state)!;
            Assert.That(pair.Client.EntMan.GetComponent<AudioComponent>(playing).PlaybackPosition, Is.EqualTo(2.5f).Within(0.01));
            audio.FinishAll();
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SelectingAnOlderCryoCharacterRetainsTheOtherStoredCharacterAndRestoresItsJob()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var session = pair.Server.PlayerMan.Sessions.Single();
            var minds = e.System<MindSystem>();
            var roles = e.System<SharedRoleSystem>();
            var jobs = e.System<SharedJobSystem>();
            var cryo = e.System<CryoSleepSystem>();
            var pod = e.SpawnEntity("MachineCryoSleepPod", map.GridCoords);
            var first = e.SpawnEntity("MobHuman", map.GridCoords);
            var second = e.SpawnEntity("MobHuman", map.GridCoords);
            void Store(EntityUid body, string job)
            {
                var mind = minds.GetOrCreateMind(session.UserId);
                minds.TransferTo(mind.Owner, body);
                roles.MindAddJobRole(mind.Owner, silent: true, jobPrototype: job);
                Assert.That(cryo.InsertBody(body, e.GetComponent<CryoSleepComponent>(pod), false), Is.True);
                cryo.AcceptCryoSleep(body, pod);
            }
            Store(first, "Contractor");
            Store(second, "Brigmedic");
            var store = (IDictionary)typeof(CryoSleepSystem).GetField("_storedBodies", Private)!.GetValue(cryo)!;
            var bodies = (IList)store[session.UserId]!;
            Assert.That(bodies.Count, Is.EqualTo(2));
            var result = typeof(CryoSleepSystem).GetMethod("TryWakeStoredBody", Private)!
                .Invoke(cryo, [session.UserId, bodies, bodies[0]]);
            Assert.That(result, Is.EqualTo(ReturnToBodyStatus.Success));
            Assert.That(session.AttachedEntity, Is.EqualTo(first));
            var returned = minds.GetOrCreateMind(session.UserId);
            Assert.That(jobs.MindHasJobWithId(returned.Owner, "Contractor"), Is.True);
            Assert.That(bodies.Count, Is.EqualTo(1));
            Assert.That(cryo.EjectBody(pod), Is.True);
            e.System<GhostSystem>().OnGhostAttempt(returned.Owner, false, true, mind: returned.Comp);
            Assert.That(cryo.TryReturnToBody(returned.Comp), Is.EqualTo(ReturnToBodyStatus.Success));
            Assert.That(session.AttachedEntity, Is.EqualTo(second));
            Assert.That(jobs.MindHasJobWithId(returned.Owner, "Brigmedic"), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SleepingNpcUsesCurrentPlayerPositionInEveryBatch()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var player = e.SpawnEntity("MobHuman", map.GridCoords);
            var npc = e.SpawnEntity("MobXenoPraetorian", map.GridCoords.Offset(Vector2.UnitX));
            var mind = e.System<MindSystem>();
            mind.TransferTo(mind.GetOrCreateMind(pair.Server.PlayerMan.Sessions.Single().UserId).Owner, player);
            var system = e.System<NPCSystem>();
            var htn = e.GetComponent<HTNComponent>(npc);
            void Start() => typeof(NPCSystem).GetMethod("StartSleepPass", Private)!.Invoke(system, null);
            void Finish()
            {
                for (var i = 0; i < 45; i++)
                    typeof(NPCSystem).GetMethod("StepSleepPass", Private)!.Invoke(system, null);
            }
            Start();
            var transform = e.System<SharedTransformSystem>();
            transform.SetCoordinates(player, map.GridCoords.Offset(new Vector2(60, 0)));
            transform.SetCoordinates(npc, map.GridCoords.Offset(new Vector2(61, 0)));
            Finish();
            Assert.That(system.IsAwake(npc, htn), Is.True, "Moving together must not make nearby NPCs sleep.");
            transform.SetCoordinates(player, map.GridCoords.Offset(new Vector2(600, 0)));
            Start(); Finish();
            Assert.That(system.IsAwake(npc, htn), Is.False, "An NPC with no nearby player must still sleep.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MusicChannelsIgnoreLateTransfersAfterStopAndRemainIndependent()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            var audio = pair.Client.System<MusicAudioSystem>();
            audio.Prepare("spk:1", "first", 0, 10, 0, 0.4f);
            audio.Prepare("spk:2", "second", 0, 10, 0, 0.8f);
            audio.Begin("spk:1", "first");
            audio.Begin("spk:2", "second");
            audio.Finish("spk:1");
            audio.Begin("spk:1", "first");
            audio.Append("spk:1", "first", [1, 2, 3], 3);
            Assert.That(audio.Complete("spk:1", "first"), Is.False);
            Assert.That(audio.StatusOf("spk:1"), Is.EqualTo(MusicPlaybackStatus.Stopped));
            Assert.That(audio.TrackOf("spk:1"), Is.Null);
            Assert.That(audio.TrackOf("spk:2"), Is.EqualTo("second"));
            Assert.That(audio.GainOf("spk:2"), Is.EqualTo(0.8f));
            audio.Prepare("spk:2", "replacement", 0, 10, 0, 0.8f);
            audio.Begin("spk:2", "second");
            audio.Append("spk:2", "second", [1, 2, 3], 3);
            Assert.That(audio.Complete("spk:2", "second"), Is.False);
            var channels = (IDictionary)typeof(MusicAudioSystem).GetField("_channels", Private)!.GetValue(audio)!;
            var state = channels["spk:2"]!;
            Assert.That(((IDictionary)state.GetType().GetField("Pending")!.GetValue(state)!).Count, Is.Zero);
            Assert.That(audio.TrackOf("spk:2"), Is.EqualTo("replacement"));
            audio.Prepare("spk:3", "paused", 0, 10, 0, 0.5f);
            audio.Pause("spk:3");
            audio.Begin("spk:3", "paused");
            Assert.That(audio.StatusOf("spk:3"), Is.EqualTo(MusicPlaybackStatus.Paused));
            audio.FinishAll();
        });
        await pair.CleanReturnAsync();
    }
}
