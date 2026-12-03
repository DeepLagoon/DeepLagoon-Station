using Robust.Shared.Serialization;

namespace Content.Shared._DeepLagoon.Shuttles;

/// <summary>Null weapon requests this actor's bindings; an empty key removes a binding.</summary>
[Serializable, NetSerializable]
public sealed class ShuttleWeaponBindingMessage(NetEntity? weapon = null, string key = "") : BoundUserInterfaceMessage
{
    public NetEntity? Weapon = weapon;
    public string Key = key;
}

[Serializable, NetSerializable]
public sealed class ShuttleWeaponBindingsMessage(Dictionary<NetEntity, string> bindings) : BoundUserInterfaceMessage
{
    public Dictionary<NetEntity, string> Bindings = bindings;
}
