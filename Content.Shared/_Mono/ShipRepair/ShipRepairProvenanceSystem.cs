using Content.Shared.Examine;
using Content.Shared._Mono.ShipRepair.Components;

namespace Content.Shared._Mono.ShipRepair;

public sealed class ShipRepairProvenanceSystem : EntitySystem
{
    public override void Initialize()
    {
        SubscribeLocalEvent<ShipRepairOriginComponent, ExaminedEvent>((Entity<ShipRepairOriginComponent> entity, ref ExaminedEvent args) =>
        {
            if (entity.Comp.Restored) args.PushMarkup(Loc.GetString("ship-repair-restored-examine"));
        });
    }
}
