using Content.Shared.FixedPoint;
using Content.Shared.Mech.Components;

namespace Content.Server._DeepLagoon.PersonalStorage;

/// <summary>Runtime fields intentionally absent from the mech's ordinary mapping data.</summary>
[RegisterComponent]
public sealed partial class PersonalStorageMechStateComponent : Component
{
    [DataField] public bool Valid;
    [DataField] public FixedPoint2 Integrity;
    [DataField] public FixedPoint2 Energy;
    [DataField] public FixedPoint2 MaxEnergy;
    [DataField] public EntityUid? SelectedEquipment;
}

public sealed partial class PersonalStorageSystem
{
    public void SaveMechState(EntityUid uid)
    {
        if (!TryComp<MechComponent>(uid, out var mech)) return;
        if (mech.PilotSlot.ContainedEntity != null) throw new InvalidOperationException("storage_invalid_item");
        var state = EnsureComp<PersonalStorageMechStateComponent>(uid);
        state.Integrity = mech.Integrity; state.Energy = mech.Energy; state.MaxEnergy = mech.MaxEnergy;
        state.SelectedEquipment = mech.CurrentSelectedEquipment; state.Valid = true;
        // This snapshot-only component has no network state.
    }

    private void OnMechStateStartup(EntityUid uid, PersonalStorageMechStateComponent state, ComponentStartup args)
    {
        if (!state.Valid || !TryComp<MechComponent>(uid, out var mech)) return;
        mech.Integrity = state.Integrity; mech.Energy = state.Energy; mech.MaxEnergy = state.MaxEnergy;
        mech.CurrentSelectedEquipment = state.SelectedEquipment;
        // A later ordinary map/parking save must not reapply an old storage HP override.
        // Explicit runtime captures refresh this component from the current mech first.
        state.Valid = false;
        Dirty(uid, mech);
    }
}
