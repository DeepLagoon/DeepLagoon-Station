using Content.Server.Destructible;
using Content.Server.Destructible.Thresholds.Triggers;
using Content.Shared._DeepLagoon.Mech;
using Content.Shared._Mono.NaniteOverlay;
using Content.Shared.Mech;
using Content.Shared.Mech.Components;
using Robust.Shared.Timing;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Eye;
using Content.Shared.FixedPoint;
using Content.Shared.Hands;
using Content.Shared.Inventory.Events;
using Content.Shared.Tools.Components;
using Content.Shared.Tools.Systems;
using Microsoft.EntityFrameworkCore.Metadata.Internal;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Content.Server._Mono.NaniteOverlay;

public sealed partial class NaniteOverlaySystem : EntitySystem
{
    [Dependency] private SharedEyeSystem _eye = default!;
    [Dependency] private SharedToolSystem _tool = default!;
    [Dependency] private SharedMechEngineeringToolsSystem _mechTools = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const string Applicating = "Applicating";
    private float _mountedRefresh;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ToolComponent, GotEquippedHandEvent>(OnToolHandEquipped);
        SubscribeLocalEvent<ToolComponent, GotEquippedEvent>(OnToolEquipped);
        SubscribeLocalEvent<ToolComponent, GotUnequippedHandEvent>(OnToolHandUnequipped);
        SubscribeLocalEvent<ToolComponent, GotUnequippedEvent>(OnToolUnequipped);
        SubscribeLocalEvent<NaniteOverlayEyeComponent, GetVisMaskEvent>(OnGetVis);

        SubscribeNetworkEvent<NaniteOverlayMessage>(OnNaniteOverlayMessage);
    }

    public override void Update(float frameTime)
    {
        _mountedRefresh -= frameTime;
        if (_mountedRefresh > 0f)
            return;
        _mountedRefresh = 0.25f;

        var pilots = EntityQueryEnumerator<MechPilotComponent>();
        while (pilots.MoveNext(out var pilot, out _))
        {
            if (CanUseMountedApplicator(pilot))
                SetMountedView(pilot);
        }

        var viewers = EntityQueryEnumerator<NaniteOverlayEyeComponent>();
        while (viewers.MoveNext(out var viewer, out var eye))
        {
            if (!eye.Mounted || CanUseMountedApplicator(viewer))
                continue;

            eye.Mounted = false;
            if (eye.Count == 0)
            {
                RemComp<NaniteOverlayEyeComponent>(viewer);
                _eye.RefreshVisibilityMask(viewer);
            }
        }
    }

    private bool CanUseMountedApplicator(EntityUid pilot)
    {
        return _mechTools.TryGetPreviewChassis(pilot, out var chassis) &&
               _mechTools.TryGetSelected(chassis, out var tool) &&
               HasComp<RipleyEngineeringClampComponent>(tool) &&
               TryComp<MechComponent>(chassis, out var mech) &&
               mech.Energy > 0 && !mech.IsPowerDisabled(_timing.CurTime) &&
               _tool.HasQuality(tool, Applicating);
    }

    private void SetMountedView(EntityUid pilot)
    {
        var eye = EnsureComp<NaniteOverlayEyeComponent>(pilot);
        if (eye.Mounted)
            return;
        eye.Mounted = true;
        if (eye.Count == 0)
            _eye.RefreshVisibilityMask(pilot);
    }

    private void OnNaniteOverlayMessage(NaniteOverlayMessage message, EntitySessionEventArgs eventArgs)
    {
        //TODO: security? idk if this could be an issue if someone spams it to lag or dos the server

        var ents = GetEntityArray(message.Targets);
        var response = new FixedPoint2[ents.Length];

        for (int i = 0; i < ents.Length; i++)
        {
            var ent = ents[i];

            if (!ent.Valid || !TryComp<DestructibleComponent>(ent, out var destructible))
            {
                response[i] = -1;
                continue;
            }

            var trigger = (DamageTrigger?)destructible.Thresholds.LastOrDefault(threshold => threshold.Trigger is DamageTrigger)?.Trigger;
            if (trigger == null)
                response[i] = -1;
            else
                response[i] = trigger.Damage;
        }

        RaiseNetworkEvent(new NaniteOverlayMessage(message.Targets, response), eventArgs.SenderSession);
    }

    private void OnEquip(EntityUid user, Entity<ToolComponent> tool)
    {
        var comp = EnsureComp<NaniteOverlayEyeComponent>(user);
        comp.Count++;

        if (comp.Count > 1 || comp.Mounted)
            return;

        _eye.RefreshVisibilityMask(user);
    }

    private void OnUnequip(EntityUid user)
    {
        if (!TryComp(user, out NaniteOverlayEyeComponent? comp))
            return;

        comp.Count--;

        if (comp.Count > 0 || comp.Mounted)
            return;

        RemComp<NaniteOverlayEyeComponent>(user);
        _eye.RefreshVisibilityMask(user);
    }

    private void OnToolHandEquipped(Entity<ToolComponent> ent, ref GotEquippedHandEvent args)
    {
        if (!HasComp<RipleyEngineeringClampComponent>(ent.Owner) && _tool.HasQuality(ent, Applicating))
            OnEquip(args.User, ent);
    }

    private void OnToolEquipped(Entity<ToolComponent> ent, ref GotEquippedEvent args)
    {
        if (!HasComp<RipleyEngineeringClampComponent>(ent.Owner) && _tool.HasQuality(ent, Applicating))
            OnEquip(args.Equipee, ent);
    }

    private void OnToolHandUnequipped(Entity<ToolComponent> ent, ref GotUnequippedHandEvent args)
    {
        if (!HasComp<RipleyEngineeringClampComponent>(ent.Owner) && _tool.HasQuality(ent, Applicating))
            OnUnequip(args.User);
    }

    private void OnToolUnequipped(Entity<ToolComponent> ent, ref GotUnequippedEvent args)
    {
        if (!HasComp<RipleyEngineeringClampComponent>(ent.Owner) && _tool.HasQuality(ent, Applicating))
            OnUnequip(args.Equipee);
    }

    private void OnGetVis(Entity<NaniteOverlayEyeComponent> ent, ref GetVisMaskEvent args)
    {
        args.VisibilityMask |= (int)VisibilityFlags.Subfloor;
    }
}
