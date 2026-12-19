// Mono - whole file
using Content.Shared.Charges.Components;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Stacks;
using Content.Shared.Whitelist;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Shared.Charges.Systems;

public abstract partial class SharedChargesSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedStackSystem _stack = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;

    private void InitializeAmmo()
    {
        SubscribeLocalEvent<LimitedChargesAmmoComponent, ExaminedEvent>(OnAmmoExamine);
        SubscribeLocalEvent<LimitedChargesAmmoComponent, AfterInteractEvent>(OnAmmoAfterInteract);
        SubscribeLocalEvent<LimitedChargesAmmoComponent, InteractUsingEvent>(OnAmmoUsingInteract);
    }

    private void OnAmmoExamine(Entity<LimitedChargesAmmoComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        var examineMessage = Loc.GetString("limited-charges-ammo-component-on-examine", ("charges", GetAmmoCharges(ent)));
        args.PushText(examineMessage);
    }

    private void RefillAmmo(Entity<LimitedChargesAmmoComponent> ent, EntityUid target, EntityUid user)
    {
        if (!TryComp<LimitedChargesComponent>(target, out var charges)
            || _whitelist.IsWhitelistFail(ent.Comp.Whitelist, target)
        )
            return;
        var count = Math.Min(charges.MaxCharges - charges.Charges, GetAmmoCharges(ent));
        if (count <= 0)
        {
            _popup.PopupClient(Loc.GetString("limited-charges-ammo-component-after-interact-full"), target, user);
            return;
        }

        _popup.PopupClient(Loc.GetString("limited-charges-ammo-component-after-interact-refilled"), target, user);
        AddCharges(target, TakeCharges(ent, count), charges);
    }

    private void OnAmmoUsingInteract(Entity<LimitedChargesAmmoComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !_timing.IsFirstTimePredicted)
            return;

        args.Handled = true;
        RefillAmmo(ent, args.Used, args.User);
    }

    private void OnAmmoAfterInteract(Entity<LimitedChargesAmmoComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || !_timing.IsFirstTimePredicted)
            return;
        if (args.Target is not { } target)
            return;

        args.Handled = true;
        RefillAmmo(ent, target, args.User);
    }

    public int GetMissingCharges(EntityUid target)
    {
        return Query.TryGetComponent(target, out var charges)
            ? charges.MaxCharges - charges.Charges
            : 0;
    }

    /// <summary>Transfers only usable charges, retaining any remaining ammo in the cartridge.</summary>
    public bool TryTransferAmmo(EntityUid target, EntityUid cartridge)
    {
        if (!Query.TryGetComponent(target, out var charges) || TerminatingOrDeleted(cartridge) ||
            !TryComp<LimitedChargesAmmoComponent>(cartridge, out var ammo) ||
            _whitelist.IsWhitelistFail(ammo.Whitelist, target))
            return false;

        Entity<LimitedChargesAmmoComponent> source = (cartridge, ammo);
        var amount = Math.Min(charges.MaxCharges - charges.Charges, GetAmmoCharges(source));
        if (amount <= 0)
            return false;

        var taken = TakeCharges(source, amount);
        if (taken <= 0)
            return false;

        AddCharges(target, taken, charges);
        return true;
    }

    public int GetAmmoCharges(Entity<LimitedChargesAmmoComponent> ent)
    {
        if (TryComp<StackComponent>(ent, out var stack))
            return ent.Comp.Charges * stack.Count;
        return ent.Comp.Charges;
    }

    public int TakeCharges(Entity<LimitedChargesAmmoComponent> ent, int upTo)
    {
        if (!TryComp<StackComponent>(ent, out var stack))
        {
            var took = Math.Min(ent.Comp.Charges, upTo);
            ent.Comp.Charges -= took;
            Dirty(ent);
            if (ent.Comp.Charges == 0 && _net.IsServer)
                QueueDel(ent);
            return took;
        }

        var takeAmount = Math.Min(stack.Count, upTo / ent.Comp.Charges);
        _stack.SetCount(ent, stack.Count - takeAmount, stack);
        return takeAmount * ent.Comp.Charges;
    }
}
