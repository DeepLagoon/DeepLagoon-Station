using System.IO;
using System.Linq;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Systems;
using Content.Shared.FixedPoint;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class WoundRestoreTests
{
    [TestCase("Heat")]
    [TestCase("Cold")]
    public async Task DamageAfterLoadContinuesTheExistingWoundOnTheCopy(string damage)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var part = em.SpawnAttachedTo("LeftArmHuman", map.GridCoords);
            var system = em.System<WoundSystem>();
            var loader = em.System<MapLoaderSystem>();
            Assert.That(system.TryInduceWound(part, damage, 2, out var original), Is.True);
            using var writer = new StringWriter();
            Assert.That(loader.TrySaveEntity(part, writer), Is.True);
            Assert.That(loader.TryLoadEntity(new StringReader(writer.ToString()), "injured arm", out var copy), Is.True);
            var restored = copy!.Value.Owner;
            var wound = system.GetWoundableWounds(restored).Single();
            Assert.That(wound.Comp.HoldingWoundable, Is.EqualTo(restored));
            var previous = wound.Comp.WoundSeverityPoint;
            Assert.That(system.TryContinueWound(restored, damage, 2, out var continued), Is.True);
            Assert.That(continued!.Value.Owner, Is.EqualTo(wound.Owner));
            Assert.That(wound.Comp.WoundSeverityPoint, Is.GreaterThan(previous));
            Assert.That(original!.Value.Comp.HoldingWoundable, Is.EqualTo(part));
            Assert.That(original.Value.Comp.WoundSeverityPoint, Is.EqualTo(FixedPoint2.New(2)));
            em.DeleteEntity(restored);
        });
        await pair.CleanReturnAsync();
    }
}
