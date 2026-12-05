namespace Content.Shared.Body.Systems;

public interface IBoneRelayEvent
{
    bool RaiseOnParent { get; }
}
