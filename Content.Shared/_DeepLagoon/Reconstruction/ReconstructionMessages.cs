using Content.Shared.Eui;
using Content.Shared.Mobs;
using Robust.Shared.Serialization;

namespace Content.Shared._DeepLagoon.Reconstruction;

public enum TraceAction : byte
{
    Seek, Follow, Search, History, Take, Pass, Preview, Share, Revoke, Return, Play, Pause, More, Chain, Area,
    BeginPan, Pan, CancelPan, Zoom, Advance, InspectShot
}

[Serializable, NetSerializable]
public sealed class TraceRequest(TraceAction action) : EuiMessageBase
{
    public TraceAction Action = action;
    public int Round, Map, Selected, Radius = 22, Hours = 24, Seconds = 30;
    public long At, Link;
    public float X, Y;
    [NonSerialized] public bool Inspecting;
    public string Query = "";
}

[Serializable, NetSerializable]
public sealed record TraceMarker(int Id, TraceShape Shape, float X, float Y, float Angle, string Name, int Count, int Parent);

[Serializable, NetSerializable]
public sealed record TraceRow(long Time, uint Tick, TraceKind Kind, int Actor, int Subject, int Target, int Source,
    int Map, float X, float Y, float EndX, float EndY, string Text, long Link, long Related);

// Private review payload only. Entity IDs are archive keys, never live NetEntities.
public readonly record struct TraceVitals(int Damage, int Critical, MobState State)
{
    // FixedPoint2 hundredths throughout, including after a checkpoint or seek.
    public bool Known => Critical > 0;
    public int Remaining => Math.Max(0, Critical - Damage);
}

public sealed record TraceSlot(int Id, int Parent, string Slot, string Label);

[Serializable, NetSerializable]
public sealed class TraceFrame : EuiStateBase
{
    public int Round, Map, Selected, Radius;
    public long Start, End, At;
    public float X, Y;
    public bool CanDrive, Playing, Preview, Truncated, Inspecting, Paused;
    public TraceAction Action;
    public int Focus;
    public TraceShape SelectedShape;
    public string Leader = "", Status = "", Notice = "", ShareUrl = "", Viewers = "", Selection = "";
    // The review worker packs the heavy part once, independently of the spectator count.
    // A metadata-only update reuses the previous payload on the same EUI.
    public byte[] Payload = [];
    [NonSerialized] public TraceMarker[] Markers = [];
    [NonSerialized] public TraceRow[] Events = [];
    [NonSerialized] public string[] Inventory = [];
    [NonSerialized] public int[] InventoryIds = [];
    [NonSerialized] public TraceSlot[] Slots = [];
    [NonSerialized] public Dictionary<int, string> Prototypes = new();
    [NonSerialized] public Dictionary<int, TraceVitals> Vitals = new();
    [NonSerialized] public Dictionary<int, string> CombatNames = new();
    [NonSerialized] public Dictionary<TraceRow, float> Damage = new();
    [NonSerialized] public TraceRow[]? MapEvents;
    public TraceRow[] Scene => MapEvents ?? Events;
    public TraceFrame Copy() => (TraceFrame)MemberwiseClone();
}
