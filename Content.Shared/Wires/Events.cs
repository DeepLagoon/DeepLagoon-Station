using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared.Wires;

[Serializable, NetSerializable]
public sealed partial class WireDoAfterEvent : DoAfterEvent
{
    [DataField("action", required: true)]
    public WiresAction Action;

    [DataField("id", required: true)]
    public int Id;

    /// <summary>Seated operator, when the chassis itself is performing the action.</summary>
    [DataField]
    public NetEntity? Operator;

    private WireDoAfterEvent()
    {
    }

    public WireDoAfterEvent(WiresAction action, int id, NetEntity? @operator = null)
    {
        Action = action;
        Id = id;
        Operator = @operator;
    }

    public override DoAfterEvent Clone() => new WireDoAfterEvent(Action, Id, Operator) { Repeat = Repeat };
}
