using System;
using System.Linq;
using System.Numerics;
using Content.Client._DeepLagoon.Reconstruction;
using Content.Shared._DeepLagoon.Reconstruction;
using NUnit.Framework;

namespace Content.Tests.Client;

[TestFixture]
public sealed class TraceMotionTests
{
    private static TraceMarker Marker(int id, float x, float y = 0, float angle = 0, int parent = 0,
        TraceShape kind = TraceShape.Person) => new(id, kind, x, y, angle, "Тест", 0, parent);

    private static TraceFrame Frame(long at, params TraceMarker[] markers) => new()
    {
        At = at, Round = 10, Map = 1, Radius = 20, Playing = true, Markers = markers,
        Status = "Шаг маршрута ≈ 1 с"
    };

    [Test]
    public void TrackingUsesTheMovingTargetAsTheCameraWhileTheDeckSlidesPast()
    {
        var a = Frame(1000, Marker(1, 0), Marker(2, 4));
        var b = Frame(2000, Marker(1, 2), Marker(2, 4));
        a.Selected = a.Focus = b.Selected = b.Focus = 1;
        b.Action = TraceAction.Advance;
        b.X = 2;
        var motion = new TraceMotion();
        motion.SetFrame(a, b);
        motion.Advance(.5f);
        Assert.That(motion[0].Position.X, Is.EqualTo(1));
        Assert.That(motion[1].Position.X - motion[0].Position.X, Is.EqualTo(3));
        b.Inspecting = true;
        motion.SetFrame(a, b);
        Assert.That(motion.Moving, Is.False);
    }

    [TestCase("Речь · Игрок · Раз · два", "Раз · два")]
    [TestCase("Радио · Инженеры · Игрок · Проверка", "[Инженеры] Проверка")]
    [TestCase("Шёпот · Имя · Тише", "(шёпот) Тише")]
    [TestCase("Эмоция · Имя · машет", "* машет *")]
    [TestCase("OOC · Имя · Не показывать", null)]
    [TestCase("КПК · Имя · Не показывать", null)]
    [TestCase("Радио · Канал · Без текста", null)]
    public void OnlyAudibleRoleplayGetsBubbles(string detail, string expected)
    {
        Assert.That(TraceMap.Speech(detail)?.Text, Is.EqualTo(expected));
    }

    [Test]
    public void ThrowUsesRecordedEndpointAndDoesNotAlsoPlayDrop()
    {
        var drop = new TraceRow(1010, 1, TraceKind.Drop, 7, 8, 0, 0, 2, 5, 6, 0, 0, "", 0, 0);
        var start = drop with { Kind = TraceKind.Action, Text = "бросок" };
        var end = start with { Time = 1400, Tick = 3, Text = "конец броска", X = 9, Y = 4 };
        var hit = end with { Time = 1300, Text = "попадание при броске" };
        var pickup = drop with { Time = 1700, Tick = 5, Kind = TraceKind.Pickup };
        var cues = TraceMap.ItemCues([pickup, end, hit, start, drop]).ToArray();
        Assert.That(cues.Select(c => c.Kind), Is.EqualTo(new[] { TraceKind.Action, TraceKind.Pickup }));
        Assert.That(cues[0].Start, Is.EqualTo(new Vector2(5, 6)));
        Assert.That(cues[0].End, Is.EqualTo(new Vector2(9, 4)));
        Assert.That(TraceMap.ItemCues([drop]).Single().Kind, Is.EqualTo(TraceKind.Drop));
        foreach (var other in new[] { end with { Map = 3 }, end with { Actor = 6 }, end with { Subject = 6 } })
        {
            var unknown = TraceMap.ItemCues([start, other]).Single();
            Assert.That(unknown.End, Is.EqualTo(unknown.Start));
        }
    }

    [Test]
    public void InterpolatesByIdOnShortestArcWithoutChangingFacts()
    {
        var before = Frame(1000, Marker(1, 0, angle: 3), Marker(2, 1));
        var after = Frame(2000, Marker(2, 5), Marker(1, 6, angle: -3));
        var motion = new TraceMotion();
        motion.SetFrame(before, after);
        motion.Advance(.5f);
        Assert.That(motion[0].Position.X, Is.EqualTo(3));
        Assert.That(motion[1].Position.X, Is.EqualTo(3));
        Assert.That(motion[1].Angle, Is.EqualTo(MathF.PI).Within(.0001));
        Assert.That(after.Markers[1].X, Is.EqualTo(6));
        motion.SetFrame(after, after.Copy());
        motion.Advance(.25f);
        Assert.That(motion[1].Position.X, Is.EqualTo(4.5f));
        motion.Advance(.5f);
        Assert.That(motion.Moving, Is.False);
        Assert.That(motion[1].Position.X, Is.EqualTo(6));
        Assert.That(motion[1].Angle, Is.EqualTo(-3));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void RotatingDeckKeepsTilesAndCrewTogether(bool centerVisible)
    {
        var anchor = centerVisible ? TraceShape.Grid : TraceShape.Wall;
        var id = centerVisible ? 10 : 9;
        var parent = centerVisible ? 0 : 10;
        var before = Frame(1000, Marker(1, 1, parent: 10), Marker(0, 2, parent: 10, kind: TraceShape.Floor),
            Marker(id, 0, parent: parent, kind: anchor));
        var after = Frame(2000, Marker(1, 4, 3, MathF.PI / 2, 10),
            Marker(0, 4, 2, MathF.PI / 2, 10, TraceShape.Floor), Marker(id, 4, 0, MathF.PI / 2, parent, anchor));
        before.Preview = after.Preview = true;
        before.Status = after.Status = "Предпросмотр";
        var motion = new TraceMotion();
        motion.SetFrame(before, after);
        motion.Advance(.5f);
        Assert.That(motion[2].Position, Is.EqualTo(new Vector2(2, 0)));
        Assert.That(Vector2.Distance(motion[1].Position, motion[2].Position), Is.EqualTo(2).Within(.0001));
        Assert.That(Vector2.Distance(motion[0].Position, motion[1].Position), Is.LessThan(.0001));
        Assert.That(motion[0].Angle, Is.EqualTo(MathF.PI / 4).Within(.0001));
    }

    [Test]
    public void CutsOnPauseSeekGapMapOrUnreliableState()
    {
        var a = Frame(1000, Marker(1, 0));
        var b = Frame(2000, Marker(1, 4));
        var motion = new TraceMotion();
        foreach (Action<TraceFrame> cut in new Action<TraceFrame>[]
        {
            f => f.Playing = false, f => f.Map++, f => f.Round++, f => f.Preview = true,
            f => f.At = 5000, f => f.At = 500, f => f.Status = "Пробел в записи",
            f => f.Status = "Идёт сбор начального состояния", f => f.Status = "Часть маршрутов удалена при ротации",
            f => f.Events = [new(1500, 3, TraceKind.Gap, 0, 0, 0, 0, 0, 0, 0, 0, 0, "", 0, 0)]
        })
        {
            var next = b.Copy();
            cut(next);
            motion.SetFrame(a, next);
            Assert.That(motion.Moving, Is.False);
            Assert.That(motion[0].Position.X, Is.EqualTo(4));
        }
        motion.SetFrame(a, b);
        motion.Advance(.15f);
        var pause = b.Copy();
        pause.Playing = false;
        motion.SetFrame(b, pause);
        Assert.That(motion.Moving, Is.False);
        Assert.That(motion[0].Position.X, Is.EqualTo(4));
    }

    [Test]
    public void OnlyContinuousObjectsMove()
    {
        var a = Frame(1000, Marker(1, 0), Marker(2, 0), Marker(3, 0), Marker(4, 0, kind: TraceShape.Item));
        var b = Frame(2000, Marker(1, 80), Marker(2, 4, parent: 10), Marker(3, 2, kind: TraceShape.Body),
            Marker(4, 3, kind: TraceShape.Item), Marker(5, 6));
        var motion = new TraceMotion();
        motion.SetFrame(a, b);
        motion.Advance(.5f);
        Assert.That(motion[0].Position.X, Is.EqualTo(80));
        Assert.That(motion[1].Position.X, Is.EqualTo(4));
        Assert.That(motion[2].Position.X, Is.EqualTo(2));
        Assert.That(motion[3].Position.X, Is.EqualTo(1.5f));
        Assert.That(motion[4].Position.X, Is.EqualTo(6));
    }
}
