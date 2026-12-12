using Robust.Shared.Prototypes;
using Robust.Shared.ViewVariables;

namespace Content.Shared._DeepLagoon.AI;

/// <summary>
/// A road waypoint placed by a mapper between strategic points. Together with the war zone
/// markers it forms the road graph that NPC drivers and convoys follow instead of driving
/// across the whole planet in a straight line.
/// </summary>
[RegisterComponent]
public sealed partial class FactionRoadWaypointComponent : Component
{
    /// <summary>Optional route name. Waypoints with the same route are preferred when building a path.</summary>
    [DataField]
    public string? Route;

    /// <summary>Whether the public bus may stop here. War zones are always bus stops.</summary>
    [DataField]
    public bool BusStop = true;

    /// <summary>Overrides the global link range when connecting this waypoint to its neighbours.</summary>
    [DataField]
    public float LinkRange;

    /// <summary>Role of the point in the road network. Checkpoints and depots slow traffic down.</summary>
    [DataField]
    public FactionRoadNodeKind Kind = FactionRoadNodeKind.Road;

    /// <summary>Speed cap in metres per second for drivers passing this node. Zero uses the role default.</summary>
    [DataField]
    public float SpeedLimit;
}

/// <summary>What a road waypoint represents; used for bus stops, speed limits and convoy weights.</summary>
public enum FactionRoadNodeKind : byte
{
    Road,
    Checkpoint,
    BusStop,
    Depot,
}

/// <summary>
/// A fixed construction spot around a faction strongpoint. Engineers build the prop indicated by
/// the anchor instead of scattering random layout pieces, and a destroyed prop is rebuilt here.
/// </summary>
[RegisterComponent]
public sealed partial class FactionBuildAnchorComponent : Component
{
    /// <summary>Prop that is assembled at this anchor.</summary>
    [DataField(required: true)]
    public EntProtoId Prop = default!;

    [DataField]
    public int WoodCost = 2;

    [DataField]
    public int SteelCost;

    /// <summary>Rotation in degrees applied to the finished prop.</summary>
    [DataField]
    public float Rotation;

    /// <summary>When true a destroyed prop is queued for reconstruction at this anchor.</summary>
    [DataField]
    public bool Rebuild = true;

    /// <summary>Set once the anchor was added to a zone's construction queue.</summary>
    [ViewVariables]
    public bool Registered;

    /// <summary>Strongpoint the anchor belongs to.</summary>
    [ViewVariables]
    public EntityUid? Zone;
}

/// <summary>
/// A checkpoint pass issued by a faction lieutenant. Guards wave the holder through a checkpoint
/// without a toll or a cargo inspection until it expires.
/// </summary>
[RegisterComponent]
public sealed partial class FactionCheckpointPassComponent : Component
{
    [DataField(required: true)]
    public ProtoId<DLFactionPrototype> Faction = default!;

    [DataField]
    public string HolderName = string.Empty;

    [ViewVariables]
    public TimeSpan Expires;
}
