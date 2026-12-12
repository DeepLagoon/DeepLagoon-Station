using System;
using Content.Shared._Mono.ShipRepair.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.ShipRepair;

public sealed partial class ShipRepairSystem
{
    protected override IDisposable BeginOriginalLookup()
        => EntityManager.System<ShipRepairLineageSystem>().BeginOriginalLookup();

    protected override bool CanReconstruct(ShipRepairEntitySpecifier spec)
        => EntityManager.System<ShipRepairLineageSystem>().Bind(spec);

    protected override bool TryGetOriginal(ShipRepairEntitySpecifier spec, out EntityUid original)
        => EntityManager.System<ShipRepairLineageSystem>().TryFindCurrent(spec, out original);

    protected override bool TryReconstructEntity(EntityUid grid, ShipRepairEntitySpecifier spec, EntProtoId prototype,
        out EntityUid entity, out string error)
        => EntityManager.System<ShipRepairLineageSystem>().TryReconstruct(grid, spec, prototype, out entity, out error);
}
