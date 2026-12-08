using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Clothing.Components;
using Content.Shared.Verbs;

namespace Content.Server._DeepLagoon.Modsuits;

public sealed partial class ModSystem
{
    // Rescue access must not grant access to modules, storage or the suit's normal UI.
    private bool CanRescueWearer(EntityUid suit, EntityUid user)
    {
        return TryComp<ModLinkComponent>(suit, out var link) && link.Wearer is {} wearer &&
               wearer != user && IsWorn(suit, wearer) && !_blocker.CanInteract(wearer, null) &&
               _blocker.CanInteract(user, suit) && _interaction.InRangeUnobstructed(user, wearer) &&
               _interaction.InRangeUnobstructed(user, suit);
    }

    private void OnRescueVerb(Entity<ModControlComponent> suit, ref GetVerbsEvent<EquipmentVerb> args)
    {
        if (!args.CanInteract || IsSealed(suit) || IsSuitBusy(suit) || !CanRescueWearer(suit, args.User))
            return;

        var user = args.User;
        args.Verbs.Add(new EquipmentVerb
        {
            Text = Loc.GetString("mod-rescue-retract"),
            Act = () => TryRetractForRescue(suit, user),
        });
    }

    public bool TryRetractForRescue(EntityUid suit, EntityUid user)
    {
        // Revalidate on execution: the patient may have recovered or moved away.
        if (!TryComp<ModControlComponent>(suit, out var control) ||
            !CanRescueWearer(suit, user) || IsSealed(suit) || IsSuitBusy((suit, control)) ||
            !TryComp<ToggleableClothingComponent>(suit, out var clothing) ||
            !TryComp<ModLinkComponent>(suit, out var link) || link.Wearer is not {} wearer)
            return false;

        foreach (var (part, slot) in clothing.ClothingUids)
        {
            if (_inventory.TryGetSlotEntity(wearer, slot, out var equipped) && equipped == part)
                SetPartDeployment((suit, control), clothing, wearer, part, false);
        }
        RefreshUi(suit);
        RefreshSuitActionIcons((suit, control));
        return _deployment.GetAttachedToggleStatus(suit) == ToggleableClothingAttachedStatus.NoneToggled;
    }
}
