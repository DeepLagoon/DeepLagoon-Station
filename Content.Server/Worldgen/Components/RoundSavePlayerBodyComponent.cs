using Robust.Shared.Network;

namespace Content.Server.Worldgen.Components;

/// <summary>
/// Marks a mob as belonging to a player so round-snapshot restore can reattach them after crash recovery.
/// </summary>
[RegisterComponent]
public sealed partial class RoundSavePlayerBodyComponent : Component
{
    [DataField]
    public NetUserId UserId;
}
