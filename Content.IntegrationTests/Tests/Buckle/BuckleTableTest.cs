using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Buckle.Components;
using Content.Shared.DragDrop;
using Content.Shared.Verbs;

namespace Content.IntegrationTests.Tests.Buckle;

public sealed class BuckleTableTest : InteractionTest
{
    protected override string PlayerPrototype => "MobVulpkanin";

    [TestCase("TableCounterMetal", "StoolBar")]
    [TestCase("Table", "Chair")]
    public async Task CannotSitThroughTable(string tablePrototype, string seatPrototype)
    {
        var table = await SpawnTarget(tablePrototype);
        TargetCoords = SEntMan.GetNetCoordinates(SEntMan.GetCoordinates(TargetCoords).Offset(Vector2.UnitX));
        await SetTile(Plating, grid: MapData.Grid);
        await SpawnTarget(seatPrototype);

        var start = Transform.GetWorldPosition(SPlayer);
        var buckle = Comp<BuckleComponent>(Player);
        var strap = Comp<StrapComponent>(Target);
        void CheckActions(bool canSit)
        {
            var seat = STarget.Value;
            Assert.That(InteractSys.InRangeUnobstructed(SPlayer, seat), Is.True);
            var drop = new CanDropTargetEvent(SPlayer, SPlayer);
            SEntMan.EventBus.RaiseLocalEvent(seat, ref drop);
            Assert.That(drop.CanDrop, Is.EqualTo(canSit));
            var verbs = Server.System<SharedVerbSystem>().GetLocalVerbs(seat, SPlayer, typeof(InteractionVerb));
            Assert.That(verbs.Any(verb => verb.Category == VerbCategory.Buckle), Is.EqualTo(canSit));
        }

        await Server.WaitAssertion(() => CheckActions(false));
        await Interact();
        Assert.Multiple(() =>
        {
            Assert.That(buckle.BuckledTo, Is.Null);
            Assert.That(strap.BuckledEntities, Is.Empty);
            Assert.That(Transform.GetWorldPosition(SPlayer), Is.EqualTo(start));
        });

        await Delete(table);
        await Server.WaitAssertion(() => CheckActions(true));
        await Interact();
        Assert.That(buckle.BuckledTo, Is.EqualTo(STarget));
    }
}
