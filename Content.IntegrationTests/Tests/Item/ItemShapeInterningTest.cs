using System.Linq;
using Content.Shared.Item;

namespace Content.IntegrationTests.Tests.Item;

[TestFixture]
public sealed class ItemShapeInterningTest
{
    [Test]
    public async Task ExplicitShapesAreSharedBetweenInstances()
    {
        await using var pair = await PoolManager.GetServerClient();

        var candidates = pair.GetPrototypesWithComponent<ItemComponent>()
            .Where(x => x.Item2.Shape != null)
            .Take(5)
            .ToList();

        Assert.That(candidates, Is.Not.Empty, "No item prototype with an explicit shape was found");

        await pair.Server.WaitAssertion(() =>
        {
            foreach (var (proto, prototypeComponent) in candidates)
            {
                var first = pair.Server.EntMan.Spawn(proto.ID);
                var second = pair.Server.EntMan.Spawn(proto.ID);

                var firstShape = pair.Server.EntMan.GetComponent<ItemComponent>(first).Shape;
                var secondShape = pair.Server.EntMan.GetComponent<ItemComponent>(second).Shape;

                Assert.Multiple(() =>
                {
                    Assert.That(firstShape, Is.Not.Null, $"{proto.ID} lost its shape");
                    Assert.That(secondShape, Is.Not.Null, $"{proto.ID} lost its shape");
                    Assert.That(firstShape, Is.SameAs(prototypeComponent.Shape),
                        $"{proto.ID} copied its shape instead of sharing the canonical list");
                    Assert.That(secondShape, Is.SameAs(firstShape),
                        $"{proto.ID} allocated a per-instance shape list");
                });

                pair.Server.EntMan.DeleteEntity(first);
                pair.Server.EntMan.DeleteEntity(second);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MissingShapesStayNull()
    {
        await using var pair = await PoolManager.GetServerClient();

        var candidates = pair.GetPrototypesWithComponent<ItemComponent>()
            .Where(x => x.Item2.Shape == null)
            .Take(5)
            .ToList();

        Assert.That(candidates, Is.Not.Empty, "No item prototype without an explicit shape was found");

        await pair.Server.WaitAssertion(() =>
        {
            foreach (var (proto, _) in candidates)
            {
                var uid = pair.Server.EntMan.Spawn(proto.ID);
                Assert.That(pair.Server.EntMan.GetComponent<ItemComponent>(uid).Shape, Is.Null,
                    $"{proto.ID} allocated an empty shape list");
                pair.Server.EntMan.DeleteEntity(uid);
            }
        });

        await pair.CleanReturnAsync();
    }
}
