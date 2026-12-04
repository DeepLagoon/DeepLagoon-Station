using Robust.Shared.GameStates;

namespace Content.Shared._DeepLagoon.Medical;

/// <summary>Artificial organ protected from biological trauma, without changing EMP behaviour.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class DeepLagoonNonOrganicOrganComponent : Component;
