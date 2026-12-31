using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace Content.Shared._DeepLagoon.ItemRepaint;

/// <summary>Cosmetic RSI variants share the item's existing layer names and equipment states.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class ItemRepaintComponent : Component
{
    [DataField(required: true)]
    public List<ItemRepaintVariant> Variants = new();

    [DataField]
    public bool RequiresSubscription = true;

    [DataField, AutoNetworkedField]
    public int Selected;

    public ItemRepaintVariant? SelectedVariant =>
        Selected >= 0 && Selected < Variants.Count ? Variants[Selected] : null;
}

[DataDefinition]
public sealed partial class ItemRepaintVariant
{
    [DataField(required: true)]
    public LocId Name;

    [DataField(required: true)]
    public ResPath Sprite;

    /// <summary>Optional separate RSI for in-hand and equipped states.</summary>
    [DataField]
    public string? EquipmentSprite;
}

[Serializable, NetSerializable]
public enum ItemRepaintUiKey : byte
{
    Key,
}
