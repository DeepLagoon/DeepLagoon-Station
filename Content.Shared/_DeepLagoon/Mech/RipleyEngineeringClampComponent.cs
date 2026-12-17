using Content.Shared.Actions;
using Robust.Shared.GameStates;

namespace Content.Shared._DeepLagoon.Mech;

/// <summary>Marks the Mk-II tool that can be used by the chassis instead of a hand.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class RipleyEngineeringClampComponent : Component;

public sealed partial class RipleyEngineeringCycleEvent : InstantActionEvent;
