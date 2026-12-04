// SPDX-License-Identifier: AGPL-3.0-or-later
// Adapted from ArcaneSS14/arcane (Shitmed / Goobstation).

using Robust.Shared.GameStates;

namespace Content.Shared._Shitmed.Medical.Surgery;

/// <summary>
/// Allows surgery through clothing when present on the surgeon's equipped gloves.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class SurgeryIgnoreClothingComponent : Component { }
