using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;

namespace Content.Server._DeepLagoon.Medical;

/// <summary>
/// A snapshot restores container membership, but HoldingWoundable is a runtime
/// reference normally set by AddWound. Reconnect loaded wounds before the first
/// damage tick without replaying wound creation or trauma events.
/// </summary>
public sealed class DeepLagoonWoundRestoreSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<WoundableComponent, ComponentStartup>(OnStartup);
    }

    private void OnStartup(EntityUid part, WoundableComponent component, ComponentStartup args)
    {
        if (component.Wounds is not { Count: > 0 } wounds || wounds.Owner != part)
            return;

        foreach (var uid in wounds.ContainedEntities)
        {
            if (!TryComp<WoundComponent>(uid, out var wound) ||
                wound.HoldingWoundable.IsValid() || TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) ||
                !TryComp(uid, out TransformComponent? transform) || transform.ParentUid != part)
                continue;

            wound.HoldingWoundable = part;
            Dirty(uid, wound);
        }
    }
}
