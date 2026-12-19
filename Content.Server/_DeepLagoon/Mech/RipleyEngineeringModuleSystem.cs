using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Shared._DeepLagoon.Mech;
using Content.Shared.Actions;
using Content.Shared.DoAfter;
using Content.Shared.Mech.Components;
using Content.Shared.Popups;
using Content.Shared.Tools;
using Content.Shared.Tools.Components;
using Content.Shared.Tools.Systems;
using Robust.Server.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.Mech;

[RegisterComponent]
public sealed partial class RipleyEngineeringControlsComponent : Component
{
    public EntityUid? CycleAction;
    public EntityUid? Viewer;
    public (EntityUid Clamp, uint Mode, bool Power, bool Busy)? LastPublished;
}

public sealed class RipleyEngineeringModuleSystem : EntitySystem
{
    private static readonly EntProtoId CycleAction = "ActionRipleyEngineeringCycle";
    private const RipleyEngineeringUiKey Key = RipleyEngineeringUiKey.Key;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedToolSystem _tools = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;

    private float _refresh;

    public override void Initialize()
    {
        SubscribeLocalEvent<RipleyEngineeringControlsComponent, EntInsertedIntoContainerMessage>(OnPilotInserted);
        SubscribeLocalEvent<RipleyEngineeringControlsComponent, RipleyEngineeringCycleEvent>(OnOpenModes);
        SubscribeLocalEvent<RipleyEngineeringControlsComponent, BoundUserInterfaceMessageAttempt>(OnUiAttempt);
        SubscribeLocalEvent<RipleyEngineeringControlsComponent, RipleyEngineeringSelectModeMessage>(OnSelectMode);
    }

    private void OnPilotInserted(EntityUid uid, RipleyEngineeringControlsComponent controls, EntInsertedIntoContainerMessage args)
    {
        if (!TryComp<MechComponent>(uid, out var mech) || args.Container != mech.PilotSlot)
            return;

        _actions.AddAction(args.Entity, ref controls.CycleAction, CycleAction, uid);
    }

    private void OnOpenModes(EntityUid uid, RipleyEngineeringControlsComponent controls, RipleyEngineeringCycleEvent args)
    {
        if (args.Handled || !TryGetPilotedMech(uid, args.Performer, out var mech))
            return;

        args.Handled = true;
        if (_ui.IsUiOpen(uid, Key, args.Performer))
        {
            StopViewing(uid, controls, args.Performer);
            return;
        }
        if (!TryGetClamp(mech, out var clamp, out var multiple))
        {
            _popup.PopupEntity(Loc.GetString("ripley-engineering-select-clamp"), uid, args.Performer);
            return;
        }

        if (!_ui.TryOpenUi(uid, Key, args.Performer))
            return;

        controls.Viewer = args.Performer;
        controls.LastPublished = null;
        Publish(uid, controls, mech, clamp, multiple);
    }

    private void OnUiAttempt(EntityUid uid, RipleyEngineeringControlsComponent controls, ref BoundUserInterfaceMessageAttempt args)
    {
        if (args.UiKey is Key &&
            (!TryGetPilotedMech(uid, args.Actor, out var mech) || !TryGetClamp(mech, out _, out _)))
            args.Cancel();
    }

    private void OnSelectMode(EntityUid uid, RipleyEngineeringControlsComponent controls, RipleyEngineeringSelectModeMessage args)
    {
        if (args.UiKey is not Key || controls.Viewer != args.Actor ||
            !_ui.IsUiOpen(uid, Key, args.Actor) ||
            !TryGetPilotedMech(uid, args.Actor, out var mech) ||
            !TryGetClamp(mech, out var clamp, out var multiple) ||
            args.Clamp != GetNetEntity(clamp) || args.Mode >= multiple.Entries.Length)
            return;

        if (IsPowered(mech) && !HasComp<ActiveDoAfterComponent>(uid) && args.Mode != multiple.CurrentEntry)
        {
            multiple.CurrentEntry = args.Mode;
            _tools.SetMultipleTool(clamp, multiple, playSound: true, user: args.Actor);
        }

        Publish(uid, controls, mech, clamp, multiple);
    }

    private bool TryGetPilotedMech(EntityUid uid, EntityUid actor, [NotNullWhen(true)] out MechComponent? mech) =>
        TryComp(uid, out mech) && !mech.Broken && mech.PilotSlot.ContainedEntity == actor &&
        TryComp<MechPilotComponent>(actor, out var pilot) && pilot.Mech == uid;

    private bool TryGetClamp(MechComponent mech, out EntityUid clamp, [NotNullWhen(true)] out MultipleToolComponent? multiple)
    {
        clamp = default;
        multiple = null;
        if (mech.CurrentSelectedEquipment is not { } selected || !mech.EquipmentContainer.Contains(selected) ||
            !HasComp<RipleyEngineeringClampComponent>(selected) || !TryComp(selected, out multiple))
            return false;

        clamp = selected;
        return true;
    }

    private bool IsPowered(MechComponent mech) => mech.Energy > 0 && !mech.IsPowerDisabled(_timing.CurTime);

    private void StopViewing(EntityUid uid, RipleyEngineeringControlsComponent controls, EntityUid actor)
    {
        controls.Viewer = null;
        controls.LastPublished = null;
        _ui.CloseUi(uid, Key, actor);
    }

    private void Publish(EntityUid uid, RipleyEngineeringControlsComponent controls, MechComponent mech, EntityUid clamp, MultipleToolComponent multiple)
    {
        var view = (Clamp: clamp, Mode: multiple.CurrentEntry, Power: IsPowered(mech), Busy: HasComp<ActiveDoAfterComponent>(uid));
        if (controls.LastPublished == view)
            return;

        controls.LastPublished = view;
        var names = new string[multiple.Entries.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var entry = multiple.Entries[i];
            if (entry.Behavior.Contains(SharedToolSystem.PulseQuality))
            {
                names[i] = "ripley-engineering-multitool";
                continue;
            }

            if (entry.Behavior.Contains("Applicating"))
            {
                names[i] = "ripley-engineering-experimental-nanite";
                continue;
            }

            names[i] = entry.Behavior.Count != 0 &&
                       _prototypes.TryIndex<ToolQualityPrototype>(entry.Behavior.First(), out var quality)
                ? quality.ToolName
                : "ripley-engineering-unknown-tool";
        }

        _ui.SetUiState(uid, Key, new RipleyEngineeringUiState(GetNetEntity(clamp), view.Mode, names, view.Power, view.Busy));
    }

    public override void Update(float frameTime)
    {
        _refresh -= frameTime;
        if (_refresh > 0f)
            return;

        _refresh = 0.25f;
        var query = EntityQueryEnumerator<RipleyEngineeringControlsComponent>();
        while (query.MoveNext(out var uid, out var controls))
        {
            if (controls.Viewer is not { } viewer)
                continue;

            if (!_ui.IsUiOpen(uid, Key, viewer))
            {
                controls.Viewer = null;
                controls.LastPublished = null;
                continue;
            }

            if (!TryGetPilotedMech(uid, viewer, out var mech) || !TryGetClamp(mech, out var clamp, out var multiple))
            {
                StopViewing(uid, controls, viewer);
                continue;
            }

            Publish(uid, controls, mech, clamp, multiple);
        }
    }
}
