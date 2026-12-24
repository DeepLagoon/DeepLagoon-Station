using System.Linq;
using Content.Shared.Item;

namespace Content.IntegrationTests.Tests.Item;

[TestFixture]
public sealed class InhandVisualsInterningTest
{
    [Test]
    public async Task ExplicitInhandVisualsAreSharedBetweenInstances()
    {
        await using var pair = await PoolManager.GetServerClient();

        var candidates = pair.GetPrototypesWithComponent<ItemComponent>()
            .Where(x => x.Item2.InhandVisuals != null)
            .Take(5)
            .ToList();

        Assert.That(candidates, Is.Not.Empty, "No item prototype with explicit in-hand visuals was found");

        await pair.Server.WaitAssertion(() =>
        {
            foreach (var (proto, prototypeComponent) in candidates)
            {
                var first = pair.Server.EntMan.Spawn(proto.ID);
                var second = pair.Server.EntMan.Spawn(proto.ID);

                var firstVisuals = pair.Server.EntMan.GetComponent<ItemComponent>(first).InhandVisuals;
                var secondVisuals = pair.Server.EntMan.GetComponent<ItemComponent>(second).InhandVisuals;

                Assert.Multiple(() =>
                {
                    Assert.That(firstVisuals, Is.Not.Null, $"{proto.ID} lost its in-hand visuals");
                    Assert.That(secondVisuals, Is.Not.Null, $"{proto.ID} lost its in-hand visuals");
                    Assert.That(firstVisuals, Is.SameAs(prototypeComponent.InhandVisuals),
                        $"{proto.ID} copied its in-hand visuals instead of sharing the canonical dictionary");
                    Assert.That(secondVisuals, Is.SameAs(firstVisuals),
                        $"{proto.ID} allocated a per-instance in-hand visuals dictionary");
                });

                pair.Server.EntMan.DeleteEntity(first);
                pair.Server.EntMan.DeleteEntity(second);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MissingInhandVisualsStayNull()
    {
        await using var pair = await PoolManager.GetServerClient();

        var candidates = pair.GetPrototypesWithComponent<ItemComponent>()
            .Where(x => x.Item2.InhandVisuals == null)
            .Take(5)
            .ToList();

        Assert.That(candidates, Is.Not.Empty, "No item prototype without explicit in-hand visuals was found");

        await pair.Server.WaitAssertion(() =>
        {
            foreach (var (proto, _) in candidates)
            {
                var uid = pair.Server.EntMan.Spawn(proto.ID);
                Assert.That(pair.Server.EntMan.GetComponent<ItemComponent>(uid).InhandVisuals, Is.Null,
                    $"{proto.ID} allocated empty in-hand visuals");
                pair.Server.EntMan.DeleteEntity(uid);
            }
        });

        await pair.CleanReturnAsync();
    }
}
