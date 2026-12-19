using Robust.Shared.Serialization;

namespace Content.Shared._DeepLagoon.Mech;

[Serializable, NetSerializable]
public enum RipleyEngineeringUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class RipleyEngineeringUiState(
    NetEntity clamp,
    uint currentMode,
    string[] modeNames,
    bool powered,
    bool busy) : BoundUserInterfaceState
{
    public readonly NetEntity Clamp = clamp;
    public readonly uint CurrentMode = currentMode;
    public readonly string[] ModeNames = modeNames;
    public readonly bool Powered = powered;
    public readonly bool Busy = busy;
}

[Serializable, NetSerializable]
public sealed class RipleyEngineeringSelectModeMessage(NetEntity clamp, uint mode) : BoundUserInterfaceMessage
{
    public readonly NetEntity Clamp = clamp;
    public readonly uint Mode = mode;
}
