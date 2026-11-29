using System.Linq;
using Content.Shared._DeepLagoon.Interaction;
using Content.Shared._Goobstation.MantisBlades;
using Content.Shared.ActionBlocker;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Emp;
using Content.Shared._Shitmed.Body.Events;
using Content.Shared.Hands.Components;
using Robust.Shared.Timing;

namespace Content.Server._Goobstation.PairedExtendable.Systems;

[RegisterComponent]
public sealed partial class MantisBladeControlsComponent : Component
{
    [DataField] public EntityUid? Action;
    [DataField] public TimeSpan NextToggle;
}

public sealed partial class MantisBladesSystem
{
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private IGameTiming _timing = default!;
    private readonly HashSet<EntityUid> _pendingBodies = new();
    private readonly Dictionary<EntityUid, EntityUid> _armOwners = new();

    private void InitializeControls()
    {
        SubscribeLocalEvent<MantisBladeArmComponent, BodyPartComponentsModifyEvent>(OnArmBodyChanged);
        SubscribeLocalEvent<MantisBladeControlsComponent, ToggleActiveMantisBladeEvent>((uid, _, ev) => ev.Handled = ToggleActiveBlade(uid));
        SubscribeLocalEvent<MantisBladeControlsComponent, ActivateEmptyHandEvent>(OnEmptyHand);
        SubscribeLocalEvent<MantisBladeControlsComponent, ComponentShutdown>((uid, comp, _) => Del(comp.Action));
    }

    private void OnArmBodyChanged(EntityUid uid, MantisBladeArmComponent arm, ref BodyPartComponentsModifyEvent ev)
    {
        _pendingBodies.Add(ev.Body);
        if (!ev.Add)
        {
            Del(arm.BladeUid); arm.BladeUid = null;
            Del(arm.ActionUid); arm.ActionUid = null;
            _armOwners.Remove(uid);
        }
    }

    private void QueueFormerOwner(EntityUid arm)
    {
        if (_armOwners.Remove(arm, out var body)) _pendingBodies.Add(body);
        else if (TryComp<BodyPartComponent>(arm, out var part) && part.Body is { } owner) _pendingBodies.Add(owner);
    }

    public override void Update(float frameTime)
    {
        foreach (var body in _pendingBodies.ToArray())
        {
            _pendingBodies.Remove(body);
            if (TerminatingOrDeleted(body) || !HasComp<BodyComponent>(body)) continue;
            var arms = _body.GetBodyChildren(body).Where(p => p.Component.Enabled && HasComp<MantisBladeArmComponent>(p.Id)).ToArray();
            if (arms.Length == 0)
            {
                RemComp<MantisBladeControlsComponent>(body);
                continue;
            }
            foreach (var part in arms)
            {
                _armOwners[part.Id] = body;
                var arm = Comp<MantisBladeArmComponent>(part.Id);
                Del(arm.ActionUid); arm.ActionUid = null;
            }
            var controls = EnsureComp<MantisBladeControlsComponent>(body);
            if (!Exists(controls.Action)) controls.Action = _actions.AddAction(body, "ActionToggleMantisBlades", body);
        }
    }

    private void OnEmptyHand(EntityUid uid, MantisBladeControlsComponent comp, ref ActivateEmptyHandEvent ev)
    {
        if (TryComp<HandsComponent>(uid, out var hands) && hands.ActiveHand?.Name == ev.Hand)
            ev.Handled = ToggleActiveBlade(uid);
    }

    internal bool ToggleActiveBlade(EntityUid uid)
    {
        if (!TryComp<MantisBladeControlsComponent>(uid, out var controls) || _timing.CurTime < controls.NextToggle ||
            !_blocker.CanInteract(uid, null) || !TryComp<HandsComponent>(uid, out var hands) || hands.ActiveHand is not { } hand) return false;
        foreach (var part in _body.GetBodyChildrenOfType(uid, BodyPartType.Arm))
        {
            var side = part.Component.Symmetry switch { BodyPartSymmetry.Left => HandLocation.Left,
                BodyPartSymmetry.Right => HandLocation.Right, _ => HandLocation.Middle };
            if (!part.Component.Enabled || side != hand.Location || !TryComp<MantisBladeArmComponent>(part.Id, out var arm)) continue;
            if (hand.HeldEntity is { } held && held != arm.BladeUid) return false;
            if (HasComp<EmpDisabledComponent>(part.Id))
            {
                _popup.PopupEntity(Loc.GetString("mantis-blade-disabled-emp"), uid, uid);
                return false;
            }
            if (!_pairedExtendable.ToggleExtendable(uid, arm.BladeProto, side, out var blade, arm.BladeUid)) return false;
            arm.BladeUid = blade;
            controls.NextToggle = _timing.CurTime + TimeSpan.FromSeconds(2);
            _audio.PlayPvs(blade == null ? arm.RetractSound : arm.ExtendSound, part.Id);
            return true;
        }
        return false;
    }
}
