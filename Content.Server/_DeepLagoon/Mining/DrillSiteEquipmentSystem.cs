using Content.Shared._DeepLagoon.Mining;
using Content.Shared._Mono.NoDeconstruct;
using Content.Shared.Construction.Components;

namespace Content.Server._DeepLagoon.Mining;

/// <summary>Identifies the permanent equipment of the public drill site.</summary>
[RegisterComponent]
public sealed partial class DrillSiteEquipmentProtectionComponent : Component;

/// <summary>Locks drill-site machines without preventing damage or normal operation.</summary>
public sealed class DrillSiteEquipmentSystem : EntitySystem
{
    private readonly HashSet<EntityUid> _pending = new();

    public override void Initialize()
    {
        SubscribeLocalEvent<LaserDrillComponent, ComponentStartup>((uid, _, _) => _pending.Add(uid));
        SubscribeLocalEvent<LaserDrillComponent, MoveEvent>(OnMoved);
        SubscribeLocalEvent<LaserDrillComponent, UnanchorAttemptEvent>(OnUnanchor);
    }

    private void OnMoved(Entity<LaserDrillComponent> ent, ref MoveEvent args) => _pending.Add(ent);

    private bool IsDrillSite(EntityUid drill) => HasComp<DrillSiteEquipmentProtectionComponent>(Transform(drill).GridUid);

    private void OnUnanchor(EntityUid uid, LaserDrillComponent comp, UnanchorAttemptEvent args)
    {
        if (IsDrillSite(uid)) args.Cancel();
    }

    public override void Update(float frameTime)
    {
        foreach (var uid in _pending)
        {
            if (TerminatingOrDeleted(uid) || !IsDrillSite(uid)) continue;
            EnsureComp<NoDeconstructComponent>(uid);
        }
        _pending.Clear();
    }
}
