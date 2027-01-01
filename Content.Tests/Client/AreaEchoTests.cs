using System.Numerics;
using Content.Goobstation.Client.Audio;
using Moq;
using NUnit.Framework;
using Robust.Shared.Audio.Effects;
using Robust.Shared.Audio.Sources;
using Robust.Shared.GameObjects;

namespace Content.Tests.Client;

[TestFixture]
public sealed class AreaEchoTests
{
    [TestCase(3, 4, "Room")]
    [TestCase(3, 30, "Hallway")]
    [TestCase(14, 14, "Auditorium")]
    [TestCase(21, 26, "ConcertHall")]
    [TestCase(36, 36, "Hangar")]
    public void DimensionsSelectAcoustics(float width, float length, string preset)
    {
        var room = RoomAcoustics.Measure(width, length, length, 1f);
        Assert.That(room.Preset, Is.EqualTo(preset));
        Assert.That(room.Delay, Is.InRange(0.002f, 0.1f));
        Assert.That(room.Decay, Is.InRange(0.1f, 4f));
        Assert.That(RoomAcoustics.Measure(length, width, length, 1f), Is.EqualTo(room));
        Assert.That(RoomAcoustics.Measure(width, length, length, 0.5f).Gain, Is.LessThan(room.Gain));
        Assert.That(RoomAcoustics.Measure(width, length, length, 0f).Gain, Is.Zero);
    }

    [Test]
    public void ReflectionUsesDeckCoordinates()
    {
        var incoming = Vector2.Normalize(new Vector2(1f, -1f));
        var vertical = AreaEchoSystem.Reflect(incoming, new Vector2(-4f, 0.5f));
        var horizontal = AreaEchoSystem.Reflect(incoming, new Vector2(0.5f, -4f));
        Assert.That(vertical, Is.EqualTo(new Vector2(-incoming.X, incoming.Y)));
        Assert.That(horizontal, Is.EqualTo(new Vector2(incoming.X, -incoming.Y)));
    }

    [Test]
    public void ReverbTransitionInterpolatesGainAndTiming()
    {
        var small = new ReverbProperties { Gain = 0.1f, DecayTime = 0.5f, ReflectionsDelay = 0.01f };
        var large = new ReverbProperties { Gain = 0.3f, DecayTime = 3.5f, ReflectionsDelay = 0.07f };
        var halfway = RoomAcoustics.Blend(small, large, 0.5f);
        Assert.That(halfway.Gain, Is.EqualTo(0.2f).Within(0.0001f));
        Assert.That(halfway.DecayTime, Is.EqualTo(2f));
        Assert.That(halfway.ReflectionsDelay, Is.EqualTo(0.04f).Within(0.0001f));
        Assert.That(RoomAcoustics.Blend(small, large, 1f), Is.EqualTo(large));
    }

    [Test]
    public void LocalRoutingNeverSeeksOrOverwritesNetworkEffect()
    {
        var source = new Mock<IAudioSource>(MockBehavior.Strict);
        var slot = Mock.Of<IAuxiliaryAudio>();
        source.Setup(s => s.SetAuxiliary(slot));
        source.Setup(s => s.SetAuxiliary(null));
        var system = new AudioEffectSystem();
        var uid = new EntityUid(1);
        for (var i = 0; i < 120; i++)
            system.Route(uid, source.Object, null, slot);

        system.Route(uid, source.Object, null, null);
        system.Route(uid, source.Object, new EntityUid(2), slot);
        system.Route(uid, source.Object, new EntityUid(2), null);
        source.Verify(s => s.SetAuxiliary(slot), Times.Once);
        source.Verify(s => s.SetAuxiliary(null), Times.Once);
        source.VerifyNoOtherCalls();
    }
}
