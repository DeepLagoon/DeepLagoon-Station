using Robust.Shared.GameStates;

namespace Content.Shared._Mono.ShipRepair.Components;

/// <summary>One persistent equipment lineage, shared by every blueprint that captured this object.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ShipRepairOriginComponent : Component
{
    [DataField, AutoNetworkedField] public Guid Identity;
    [DataField, AutoNetworkedField] public long Generation;
    [DataField, AutoNetworkedField] public bool Restored;
}
