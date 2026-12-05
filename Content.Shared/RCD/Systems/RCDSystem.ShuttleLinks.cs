using Content.Shared.RCD.Components;
using Robust.Shared.Map.Components;

namespace Content.Shared.RCD.Systems;

public partial class RCDSystem
{
    private void InitializeShuttleLinks()
    {
        if (!_net.IsServer)
            return;

        SubscribeLocalEvent<RCDComponent, ComponentStartup>(OnShuttleLinkStartup);
        // The map system owns the directed MapGrid lifecycle subscriptions.
        EntityManager.ComponentRemoved += OnLinkedGridRemoved;
    }

    public override void Shutdown()
    {
        if (_net.IsServer)
            EntityManager.ComponentRemoved -= OnLinkedGridRemoved;

        base.Shutdown();
    }

    private void OnShuttleLinkStartup(EntityUid uid, RCDComponent component, ComponentStartup args)
    {
        if (component.LinkedShuttleUid is not { } target ||
            !TerminatingOrDeleted(target) && HasComp<MapGridComponent>(target))
            return;

        component.LinkedShuttleUid = null;
        Dirty(uid, component);
    }

    private void OnLinkedGridRemoved(RemovedComponentEventArgs args)
    {
        // Runs during both grid deletion and explicit component removal, before the next PVS state.
        if (args.BaseArgs.Component is MapGridComponent)
            ClearShuttleLinks(args.BaseArgs.Owner);
    }

    private void ClearShuttleLinks(EntityUid shuttle)
    {
        // Include paused RCDs, such as tools in parked shuttles or inactive maps.
        var query = AllEntityQuery<RCDComponent>();
        while (query.MoveNext(out var uid, out var rcd))
        {
            if (rcd.LinkedShuttleUid != shuttle || TerminatingOrDeleted(uid))
                continue;

            rcd.LinkedShuttleUid = null;
            Dirty(uid, rcd);
        }
    }
}
