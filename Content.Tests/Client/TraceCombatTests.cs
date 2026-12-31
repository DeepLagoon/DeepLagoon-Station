using System.Linq;
using Content.Client._DeepLagoon.Reconstruction;
using Content.Shared._DeepLagoon.Reconstruction;
using Content.Shared.Mobs;
using NUnit.Framework;

namespace Content.Tests.Client;

[TestFixture]
public sealed class TraceCombatTests
{
    private static TraceRow Row(TraceKind kind, int target = 0, long link = 5, int time = 100, int actor = 7,
        string text = "") => new(time, 2, kind, actor, kind == TraceKind.Shot ? 9 : 13, target,
            kind == TraceKind.Shot ? 0 : 9, 1, 0, 0, 1, 1, text, link, 77);

    [Test]
    public void ReflectedProjectileKeepsOriginalShooterAndCountsDamageOnlyOnce()
    {
        var back = Row(TraceKind.FlightSegment);
        var damage = Row(TraceKind.Damage, 7);
        var frame = new TraceFrame
        {
            At = 100,
            MapEvents = [Row(TraceKind.ShotEnd), damage, Row(TraceKind.Impact, 7), back, Row(TraceKind.Reflect, 8),
                Row(TraceKind.Impact, 8), Row(TraceKind.Shot, 42), Row(TraceKind.ShotAttempt)],
            Damage = { [damage] = 13.25f }
        };
        var combat = new TraceCombat(frame);
        var shot = combat.Bursts.Single().Shots.Single();
        Assert.That(shot.Weapon, Is.EqualTo(9));
        Assert.That(shot.First.Actor, Is.EqualTo(7));
        Assert.That(shot.Contacts.Select(c => c.Row.Kind), Is.EqualTo(new[] { TraceKind.Reflect, TraceKind.Damage }));
        Assert.That(combat.Returns, Does.Contain(back));
        Assert.That(combat.Damage[7], Is.EqualTo(13.25f));
        Assert.That(combat.Damage.ContainsKey(8), Is.False);
        Assert.That(combat.Participants.Contains(42), Is.False);
        Assert.That(TraceCombat.Health(default), Is.EqualTo("HP неизвестно"));
        Assert.That(TraceCombat.Health(new TraceVitals(11001, 10000, MobState.Critical)), Is.EqualTo("0/100 HP · крит"));
        frame.Preview = true;
        Assert.That(new TraceCombat(frame).Bursts, Is.Empty);
    }

    [Test]
    public void SeparateGunsAndOutcomesInOneSalvoAreNeverInferredFromAim()
    {
        var frame = new TraceFrame { At = 3000, Events =
        [
            Row(TraceKind.Shot, 12, 9, 3001),
            Row(TraceKind.Shot, 12, 8, 2800),
            Row(TraceKind.Shot, 12, 7, 210, 8),
            Row(TraceKind.ShotEnd, link: 6, time: 205, text: "удалён, причина неизвестна"),
            Row(TraceKind.Shot, 12, 6, 200),
            Row(TraceKind.ShotEnd, text: "луч без контакта"),
            Row(TraceKind.Shot, 12)
        ] };
        var combat = new TraceCombat(frame);
        Assert.That(combat.Bursts, Has.Count.EqualTo(3));
        var burst = combat.Bursts.Single(b => b.Shots.Count == 2);
        Assert.That(burst.First.Miss, Is.True);
        Assert.That(burst.Shots.Last().Miss, Is.False);
        Assert.That(combat.Damage, Is.Empty);
    }
}
