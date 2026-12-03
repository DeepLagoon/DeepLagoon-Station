using Robust.Shared.Serialization;
using System.Numerics;
using Robust.Shared.Map;
using Content.Shared.Shuttles.BUIStates;

namespace Content.Shared._Mono.FireControl;

[Serializable, NetSerializable]
public sealed class FireControlConsoleUpdateEvent : EntityEventArgs
{
}

[Serializable, NetSerializable]
public sealed class FireControlConsoleBoundInterfaceState : BoundUserInterfaceState
{
    public Content.Shared.Exodus.ShipShields.ShipShieldState? ShieldState;
    public bool Connected;
    public FireControllableEntry[] FireControllables;
    public NavInterfaceState NavState;
    public Vector2[] DestroyedWeapons = Array.Empty<Vector2>();

    public FireControlConsoleBoundInterfaceState(bool connected, FireControllableEntry[] fireControllables, NavInterfaceState navState)
    {
        Connected = connected;
        FireControllables = fireControllables;
        NavState = navState;
    }
}

[Serializable, NetSerializable]
public enum FireControlConsoleUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class FireControlConsoleRefreshServerMessage : BoundUserInterfaceMessage
{

}

[Serializable, NetSerializable]
public sealed class FireControlConsoleFireMessage : BoundUserInterfaceMessage
{
    public List<NetEntity> Selected;
    public NetCoordinates Coordinates;
    public FireControlConsoleFireMessage(List<NetEntity> selected, NetCoordinates coordinates)
    {
        Selected = selected;
        Coordinates = coordinates;
    }
}

[Serializable, NetSerializable]
public sealed class FireControlAimMessage : BoundUserInterfaceMessage
{
    public readonly NetCoordinates Position;

    public FireControlAimMessage(NetCoordinates position) => Position = position;
}

/// <summary>
/// Event raised when a fire control console wants to fire weapons at specific coordinates.
/// Used for tracking cursor position.
/// </summary>
public sealed class FireControlConsoleFireEvent : EntityEventArgs
{
    /// <summary>
    /// The coordinates of the cursor/firing position
    /// </summary>
    public NetCoordinates Coordinates;

    /// <summary>
    /// The weapons selected to fire
    /// </summary>
    public List<NetEntity> Selected;

    public FireControlConsoleFireEvent(NetCoordinates coordinates, List<NetEntity> selected)
    {
        Coordinates = coordinates;
        Selected = selected;
    }
}

[Serializable, NetSerializable]
public struct FireControllableEntry
{
    // The pilot may be outside a weapon's PVS. Its card must still have a
    // prototype sprite and the authoritative category.
    public string? Prototype;
    public Content.Shared._Mono.ShipGuns.ShipGunType? WeaponType;
    /// <summary>
    /// The entity in question
    /// </summary>
    public NetEntity NetEntity;

    /// <summary>
    /// Location of the entity
    /// </summary>
    public NetCoordinates Coordinates;

    /// <summary>
    /// Display name of the entity
    /// </summary>
    public string Name;

    /// <summary>
    /// Current ammunition count.
    /// </summary>
    public int? AmmoCount;

    /// <summary>
    /// Whether this weapon has manual reload.
    /// </summary>
    public bool HasManualReload;

    /// <summary>
    /// Whether this weapon ignores line-of-sight restrictions.
    /// </summary>
    public bool IgnoresLos;
    public TimeSpan NextFire;
    public float ReloadDuration;

    public FireControllableEntry(NetEntity entity, NetCoordinates coordinates, string name, int? ammoCount = null, bool hasManualReload = false, bool ignoresLos = false)
    {
        NetEntity = entity;
        Coordinates = coordinates;
        Name = name;
        AmmoCount = ammoCount;
        HasManualReload = hasManualReload;
        IgnoresLos = ignoresLos;
        NextFire = TimeSpan.Zero;
        ReloadDuration = 0;
    }
}
