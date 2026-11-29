using Content.Server.Storage.EntitySystems;
using Content.Server.Storage.Components;
using Content.Shared._DeepLagoon.Economy;
using Content.Shared.Storage.Components;
using Content.Shared.Verbs;

namespace Content.Server._DeepLagoon.Economy;

public sealed class IndustrialMachineControlsSystem : EntitySystem
{
    [Dependency] private EntityStorageSystem _storage = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<IndustrialMachineControlsComponent, GetVerbsEvent<AlternativeVerb>>(OnAlternative);
    }

    private void OnAlternative(EntityUid uid, IndustrialMachineControlsComponent comp, GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !TryComp<EntityStorageComponent>(uid, out var storage)) return;
        var actor = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString(storage.Open ? "industrial-machine-close" : "industrial-machine-open"),
            Priority = 4,
            Act = () => _storage.ToggleOpen(actor, uid),
        });
    }
}
