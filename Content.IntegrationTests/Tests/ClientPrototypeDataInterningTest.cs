using System.Linq;
using Content.Client._Goobstation.Clothing.Components;
using Content.Client.DamageState;
using Content.Client.Guidebook.Components;
using Content.Client.IconSmoothing;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;

namespace Content.IntegrationTests.Tests;

/// <summary>
///     Static client visual data must be allocated once per prototype, not once per entity.
/// </summary>
[TestFixture]
public sealed class ClientPrototypeDataInterningTest
{
    [Test]
    public async Task IconSmoothGroupsAreShared()
    {
        await using var pair = await PoolManager.GetServerClient();

        var factory = pair.Client.Resolve<IComponentFactory>();
        var candidates = pair.Client.ProtoMan.EnumeratePrototypes<EntityPrototype>()
            .Where(x => !x.Abstract && !pair.IsTestPrototype(x))
            .Where(x => x.Components.TryGetComponent<IconSmoothComponent>(factory, out var comp)
                        && (comp.Groups.Count > 0 || comp.CanSmoothWith.Count > 0))
            .Take(5)
            .ToList();

        Assert.That(candidates, Is.Not.Empty, "No prototype with icon-smoothing groups was found");

        await pair.Client.WaitAssertion(() =>
        {
            var serialization = pair.Client.Resolve<ISerializationManager>();

            foreach (var proto in candidates)
            {
                if (!proto.Components.TryGetComponent(factory, out IconSmoothComponent? component))
                    continue;

                var copy = serialization.CreateCopy(component);

                Assert.Multiple(() =>
                {
                    Assert.That(copy.Groups, Is.SameAs(component.Groups), $"{proto.ID} copied Groups");
                    Assert.That(copy.CanSmoothWith, Is.SameAs(component.CanSmoothWith),
                        $"{proto.ID} copied CanSmoothWith");
                });
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DamageStateVisualsAreShared()
    {
        await using var pair = await PoolManager.GetServerClient();

        var factory = pair.Client.Resolve<IComponentFactory>();
        var candidates = pair.Client.ProtoMan.EnumeratePrototypes<EntityPrototype>()
            .Where(x => !x.Abstract && !pair.IsTestPrototype(x))
            .Where(x => x.Components.TryGetComponent<DamageStateVisualsComponent>(factory, out _))
            .Take(5)
            .ToList();

        Assert.That(candidates, Is.Not.Empty, "No prototype with damage-state visuals was found");

        await pair.Client.WaitAssertion(() =>
        {
            var serialization = pair.Client.Resolve<ISerializationManager>();

            foreach (var proto in candidates)
            {
                if (!proto.Components.TryGetComponent(factory, out DamageStateVisualsComponent? component))
                    continue;

                var copy = serialization.CreateCopy(component);

                Assert.Multiple(() =>
                {
                    Assert.That(copy.States, Is.SameAs(component.States),
                        $"{proto.ID} copied damage-state visuals");
                });
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GuideListsAreShared()
    {
        await using var pair = await PoolManager.GetServerClient();

        var factory = pair.Client.Resolve<IComponentFactory>();
        var candidates = pair.Client.ProtoMan.EnumeratePrototypes<EntityPrototype>()
            .Where(x => !x.Abstract && !pair.IsTestPrototype(x))
            .Where(x => x.Components.TryGetComponent<GuideHelpComponent>(factory, out var comp)
                        && comp.Guides.Count > 0)
            .Take(5)
            .ToList();

        Assert.That(candidates, Is.Not.Empty, "No prototype with a guide list was found");

        await pair.Client.WaitAssertion(() =>
        {
            var serialization = pair.Client.Resolve<ISerializationManager>();

            foreach (var proto in candidates)
            {
                if (!proto.Components.TryGetComponent(factory, out GuideHelpComponent? component))
                    continue;

                var copy = serialization.CreateCopy(component);

                Assert.Multiple(() =>
                {
                    Assert.That(copy.Guides, Is.SameAs(component.Guides), $"{proto.ID} copied its guide list");
                });
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SealableClothingVisualsAreShared()
    {
        await using var pair = await PoolManager.GetServerClient();

        var factory = pair.Client.Resolve<IComponentFactory>();
        var candidates = pair.Client.ProtoMan.EnumeratePrototypes<EntityPrototype>()
            .Where(x => !x.Abstract && !pair.IsTestPrototype(x))
            .Where(x => x.Components.TryGetComponent<SealableClothingVisualsComponent>(factory, out var comp)
                        && comp.ClothingVisuals.Count > 0)
            .Take(5)
            .ToList();

        Assert.That(candidates, Is.Not.Empty, "No prototype with sealed-clothing visuals was found");

        await pair.Client.WaitAssertion(() =>
        {
            var serialization = pair.Client.Resolve<ISerializationManager>();

            foreach (var proto in candidates)
            {
                if (!proto.Components.TryGetComponent(factory, out SealableClothingVisualsComponent? component))
                    continue;

                var copy = serialization.CreateCopy(component);

                Assert.Multiple(() =>
                {
                    Assert.That(copy.ClothingVisuals, Is.SameAs(component.ClothingVisuals),
                        $"{proto.ID} copied sealed-clothing visuals");
                });
            }
        });

        await pair.CleanReturnAsync();
    }
}
