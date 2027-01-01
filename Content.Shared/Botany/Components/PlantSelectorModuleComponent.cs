using Robust.Shared.Audio;
using Robust.Shared.Serialization;

namespace Content.Shared.Botany.Components;

/// <summary>Marks a removable selector accepted by a plant analyzer's module socket.</summary>
[RegisterComponent]
public sealed partial class PlantSelectorModuleComponent : Component
{
    public const string SlotId = "plant-selector-module";

    [DataField]
    public SoundSpecifier ScanCompleteSound = new SoundPathSpecifier("/Audio/Items/Medical/healthscanner.ogg");
}

[Serializable, NetSerializable]
public enum PlantSelectorMountVisuals : byte
{
    Installed
}
