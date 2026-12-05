using Content.Server.Research.Systems;
using Content.Shared._DeepLagoon.Medical;
using Content.Shared.Research.Components;

namespace Content.Server._DeepLagoon.Medical;

/// <summary>Synchronize surgical protocols when the connected research database changes.</summary>
public sealed class DeepLagoonSurgeryConsoleSyncSystem : EntitySystem
{
    [Dependency] private ResearchSystem _research = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DeepLagoonSurgeryConsoleComponent, TechnologyDatabaseModifiedEvent>(OnDatabaseModified);
    }

    private void OnDatabaseModified(Entity<DeepLagoonSurgeryConsoleComponent> ent, ref TechnologyDatabaseModifiedEvent args)
    {
        if (!TerminatingOrDeleted(ent.Owner))
            _research.SyncClientWithServer(ent.Owner);
    }
}
