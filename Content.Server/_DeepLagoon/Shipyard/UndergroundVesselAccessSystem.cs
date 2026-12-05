using System.Linq;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Access;
using Content.Shared.Access.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._DeepLagoon.Shipyard;

/// <summary>Retains the faction access of a purchased Underground vessel across parking and recovery.</summary>
[RegisterComponent]
public sealed partial class UndergroundVesselAccessComponent : Component { }

public sealed partial class UndergroundVesselAccessSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ShipyardShuttlePurchaseEvent>(OnPurchased);
        SubscribeLocalEvent<UndergroundVesselAccessComponent, ComponentStartup>(OnStartup);
    }

    private void OnPurchased(ShipyardShuttlePurchaseEvent args)
    {
        if (TryComp<VesselComponent>(args.Shuttle, out var vessel) &&
            _prototypes.TryIndex(vessel.VesselId, out var prototype) && prototype.Group == ShipyardConsoleUiKey.Syndicate)
            EnsureComp<UndergroundVesselAccessComponent>(args.Shuttle);
    }

    private void OnStartup(EntityUid uid, UndergroundVesselAccessComponent comp, ComponentStartup args)
    {
        // Work on this purchased grid, including the electronics inside its doors. Shared map assets
        // (e.g. Gungnir used by both factions) and ships bought by the Phaethon Dynasty keep their access.
        var readers = EntityQueryEnumerator<AccessReaderComponent, TransformComponent>();
        while (readers.MoveNext(out var readerUid, out var reader, out var transform))
        {
            if (transform.GridUid != uid) continue;
            var changed = false;
            foreach (var group in reader.AccessLists)
            {
                var legacy = group.Where(tag => tag.Id is "Pirate" or "PDVCommand" or "GrandVizier" or "SyndicateAgent" or "NuclearOperative").ToArray();
                if (legacy.Length == 0) continue;
                foreach (var tag in legacy) group.Remove(tag);
                group.Add("Underground");
                changed = true;
            }
            if (!changed) continue;
            Dirty(readerUid, reader);
            RaiseLocalEvent(readerUid, new AccessReaderConfigurationChangedEvent());
        }
    }
}
