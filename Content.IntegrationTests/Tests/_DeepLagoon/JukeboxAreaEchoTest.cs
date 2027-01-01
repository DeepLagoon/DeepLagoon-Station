using System.Linq;
using Content.Goobstation.Client.Audio;
using Content.IntegrationTests.Tests.Movement;
using Content.Shared._Mono.CCVar;
using Content.Shared.Audio.Jukebox;
using Robust.Client.Graphics;
using Robust.Shared.Audio.Components;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Graphics;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

public sealed class JukeboxAreaEchoTest : MovementTest
{
    [Test]
    public async Task RecalculatingRoomLeavesReplicatedTrackAlone()
    {
        NetEntity stream = default;
        await Server.WaitAssertion(() =>
        {
            var uid = SEntMan.SpawnEntity("DLPortableJukebox", SEntMan.GetCoordinates(PlayerCoords));
            var track = Server.ResolveDependency<IPrototypeManager>().EnumeratePrototypes<JukeboxPrototype>().First();
            SEntMan.EventBus.RaiseLocalEvent(uid, new JukeboxQueueMessage(JukeboxAction.PlayTrack, track.ID));
            stream = SEntMan.GetNetEntity(SEntMan.GetComponent<JukeboxComponent>(uid).AudioStream!.Value);
        });
        await RunTicks(10);
        await Client.WaitAssertion(() =>
        {
            var eye = Client.ResolveDependency<IEyeManager>();
            var oldEye = eye.CurrentEye;
            var config = Client.ResolveDependency<IConfigurationManager>();
            var enabled = config.GetCVar(MonoCVars.AreaEchoEnabled);
            var reflections = config.GetCVar(MonoCVars.AreaEchoReflectionCount);
            var source = CEntMan.GetEntity(stream);
            var audio = CEntMan.GetComponent<AudioComponent>(source);
            var effects = CEntMan.System<AudioEffectSystem>();
            var echo = CEntMan.System<AreaEchoSystem>();
            var tick = audio.LastModifiedTick;
            var start = audio.AudioStart;
            var slot = audio.Auxiliary;
            try
            {
                eye.CurrentEye = new Eye { Position = CEntMan.System<SharedTransformSystem>().GetMapCoordinates(CPlayer) };
                config.SetCVar(MonoCVars.AreaEchoEnabled, true);
                foreach (var bounces in new[] { 0, 1, 2, 0 })
                {
                    config.SetCVar(MonoCVars.AreaEchoReflectionCount, bounces);
                    for (var i = 0; i < 32; i++)
                        echo.FrameUpdate(1f / 60f);
                    Assert.That(echo.RoomGain, Is.GreaterThan(0f));
                    Assert.That(effects.HasRoomEffect(source), Is.True);
                    Assert.That(audio.LastModifiedTick, Is.EqualTo(tick));
                    Assert.That(audio.AudioStart, Is.EqualTo(start));
                    Assert.That(audio.Auxiliary, Is.EqualTo(slot));
                }
                config.SetCVar(MonoCVars.AreaEchoEnabled, false);
                echo.FrameUpdate(1f / 60f);
                Assert.That(echo.RoomGain, Is.Zero);
                Assert.That(effects.HasRoomEffect(source), Is.False);
                Assert.That(audio.LastModifiedTick, Is.EqualTo(tick));
            }
            finally
            {
                config.SetCVar(MonoCVars.AreaEchoReflectionCount, reflections);
                config.SetCVar(MonoCVars.AreaEchoEnabled, enabled);
                eye.CurrentEye = oldEye;
            }
        });
    }
}
