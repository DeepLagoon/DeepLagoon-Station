namespace Content.Shared._DeepLagoon.Interaction;

[ByRefEvent]
public struct ActivateEmptyHandEvent(string hand)
{
    public readonly string Hand = hand;
    public bool Handled;
}
