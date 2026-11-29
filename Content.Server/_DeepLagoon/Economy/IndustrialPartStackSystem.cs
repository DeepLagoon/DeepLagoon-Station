using System.Linq;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Cargo.Components;
using Content.Shared.Damage;
using Content.Shared.Examine;
using Content.Shared.Nutrition.Components;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Stacks;
using Robust.Shared.Containers;

namespace Content.Server._DeepLagoon.Economy;

/// <summary>Industrial parts are interchangeable only while empty, closed and undamaged.</summary>
[RegisterComponent]
public sealed partial class IndustrialPartStackComponent : Component
{
}

public sealed class IndustrialPartStackSystem : EntitySystem
{
    public override void Initialize()
    {
        SubscribeLocalEvent<IndustrialPartStackComponent, OpenableOpenAttemptEvent>(OnOpen);
        SubscribeLocalEvent<IndustrialPartStackComponent, SolutionAccessAttemptEvent>(OnSolutionAccess);
        SubscribeLocalEvent<IndustrialPartStackComponent, ExaminedEvent>(OnExamined);
    }

    private void OnExamined(Entity<IndustrialPartStackComponent> ent, ref ExaminedEvent args)
    {
        if (HasComp<OpenableComponent>(ent) && TryComp<StackComponent>(ent, out var stack) && stack.Count > 1)
            args.PushMarkup(Loc.GetString("industrial-part-stack-separate-bin"));
    }

    private void OnOpen(Entity<IndustrialPartStackComponent> ent, ref OpenableOpenAttemptEvent args)
    {
        // Separate one bin before using it as a chemical container.
        if (TryComp<StackComponent>(ent, out var stack) && stack.Count > 1)
            args.Cancelled = true;
    }

    private void OnSolutionAccess(Entity<IndustrialPartStackComponent> ent, ref SolutionAccessAttemptEvent args)
    {
        if (TryComp<StackComponent>(ent, out var stack) && stack.Count > 1)
            args.Cancelled = true;
    }

    public bool CanStack(EntityUid uid)
    {
        if (!HasComp<IndustrialPartStackComponent>(uid))
            return true;
        if (TryComp<OpenableComponent>(uid, out var openable) && openable.Opened ||
            TryComp<DamageableComponent>(uid, out var damageable) && damageable.TotalDamage > 0)
            return false;

        // Inspect the solution entities directly: normal solution access is deliberately
        // blocked on a pile, and must not hide an already filled bin during merge checks.
        return !TryComp<ContainerManagerComponent>(uid, out var containers) ||
            containers.Containers.Values.All(container => container.ContainedEntities.All(item =>
                !TryComp<SolutionComponent>(item, out var solution) || solution.Solution.Volume == 0));
    }

    public bool CanMerge(EntityUid donor, EntityUid recipient)
    {
        if (!CanStack(donor) || !CanStack(recipient))
            return false;
        // Lathes may discount product value. Do not let combining differently priced
        // products turn the cheaper units into the recipient's more expensive units.
        if (!HasComp<IndustrialPartStackComponent>(donor) ||
            !TryComp<StackPriceComponent>(donor, out var source) ||
            !TryComp<StackPriceComponent>(recipient, out var target))
            return true;
        if (source.Price != target.Price)
            return false;
        if (source.Price != 0)
            return true;

        // Pricing uses StaticPrice when the stack contribution is zero.
        var donorFallback = TryComp<StaticPriceComponent>(donor, out var donorPrice) ? donorPrice.Price : 0;
        var recipientFallback = TryComp<StaticPriceComponent>(recipient, out var recipientPrice) ? recipientPrice.Price : 0;
        return donorFallback == recipientFallback;
    }

    public void CopyUnitPrice(EntityUid source, EntityUid target)
    {
        if (!HasComp<IndustrialPartStackComponent>(source))
            return;
        if (TryComp<StackPriceComponent>(source, out var price) &&
            TryComp<StackPriceComponent>(target, out var targetPrice))
            targetPrice.Price = price.Price;
        if (TryComp<StaticPriceComponent>(source, out var fallback) &&
            TryComp<StaticPriceComponent>(target, out var targetFallback))
            targetFallback.Price = fallback.Price;
    }
}
