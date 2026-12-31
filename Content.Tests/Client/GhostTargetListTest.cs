using System.Linq;
using Content.Client.UserInterface.Systems.Ghost.Controls;
using Content.Shared.Ghost;
using NUnit.Framework;
using Robust.Shared.GameObjects;

namespace Content.Tests.Client;

[TestFixture]
public sealed class GhostTargetListTest
{
    private static GhostTargetList Create()
    {
        var list = new GhostTargetList();
        list.SetTargets([
            new(new GhostWarp(new NetEntity(1), "Ada", GhostWarpKind.Dead, "MMCEmployee"), "MMC", "Мэйё", "Сотрудник ММС", "JobIconMMCEmployee"),
            new(new GhostWarp(new NetEntity(2), "Ada", GhostWarpKind.Ghost, "MMCEmployee"), "MMC", "Мэйё", "Сотрудник ММС", "JobIconMMCEmployee"),
            new(new GhostWarp(new NetEntity(3), "Ben", GhostWarpKind.Critical, "MMCEmployee", true), "MMC", "Мэйё", "Сотрудник ММС", "JobIconMMCEmployee"),
            new(new GhostWarp(new NetEntity(4), "Cam", GhostWarpKind.Dead, null, true), "None", "Без фракции", "Без должности", "JobIconUnknown"),
            new(new GhostWarp(new NetEntity(5), "Port", GhostWarpKind.Point), "None", "Без фракции", "", ""),
            new(new GhostWarp(new NetEntity(6), "Dan", GhostWarpKind.Alive, "MMCLiason"), "MMC", "Мэйё", "Представитель ММС", "JobIconMMCLiason"),
        ]);
        list.Project("Призраки");
        return list;
    }

    [Test]
    public void BodyAndGhostAreSeparateAndOnlyDuplicateJobsNest()
    {
        var list = Create();
        Assert.That(list.Rows.Single(r => r.Kind == "role").Count, Is.EqualTo(2));
        Assert.That(list.Rows.Count(r => r.Nested), Is.EqualTo(2));
        Assert.That(list.Counts["all"], Is.EqualTo(5));
        Assert.That(list.PointCount, Is.EqualTo(1));
        list.Change("toggle", "MMC/MMCEmployee");
        list.Project("Призраки");
        Assert.That(list.Rows.Count(r => r.Text == "Ada"), Is.EqualTo(1));
        list.Change("search", "Ada");
        list.Project("Призраки");
        Assert.That(list.Rows.Where(r => r.Text == "Ada").Select(r => r.Id), Is.EquivalentTo(new[] { "1", "2" }));
        list.Change("search", "");
        list.Project("Призраки");
        Assert.That(list.Rows.Count(r => r.Text == "Ada"), Is.EqualTo(1));
        list.Change("map", "");
        list.Project("Призраки");
        Assert.That(list.Rows.Single().Text, Is.EqualTo("Port"));
    }

    [Test]
    public void DisconnectedIsOrthogonalAndCriticalIsAlive()
    {
        var list = Create();
        Assert.That(list.Counts["live"], Is.EqualTo(2));
        Assert.That(list.Counts["dead"], Is.EqualTo(2));
        Assert.That(list.Counts["off"], Is.EqualTo(2));
        list.Change("filter", "off");
        list.Project("Призраки");
        Assert.That(list.Rows.Where(r => r.Person != null).Select(r => r.Person.State), Is.EquivalentTo(new[] { "crit", "dead" }));
        list.Change("company", "MMC");
        list.Project("Призраки");
        Assert.That(list.Rows.Single(r => r.Person != null).Text, Is.EqualTo("Ben"));
        list.Change("filter", "live");
        list.Change("search", "сотрудник");
        list.Project("Призраки");
        Assert.That(list.Rows.Single(r => r.Person != null).Person.State, Is.EqualTo("crit"));
        list.Change("reset", "");
        list.Change("search", "без фракции");
        list.Project("Призраки");
        Assert.That(list.Rows.Single(r => r.Person != null).Text, Is.EqualTo("Cam"));
    }
}
