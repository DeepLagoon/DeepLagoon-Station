using Content.Shared.Administration.Logs;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Database;
using Content.Shared.Interaction;
using Content.Shared.Labels.Components;
using Content.Shared.Popups;

namespace Content.Shared.Botany.Items.Systems;

/// <summary>
/// System for taking a sample of a plant.
/// </summary>
public sealed partial class BotanySeedSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        _dataQuery = GetEntityQuery<PlantDataComponent>();
        _trayQuery = GetEntityQuery<PlantTrayComponent>();
        SubscribeLocalEvent<SeedComponent, AfterInteractEvent>(OnAfterInteract);
        SubscribeLocalEvent<SeedComponent, PlantAnalyzerAttemptEvent>(OnPlantAnalyzerAttempt);
        SubscribeLocalEvent<PlantTrayComponent, PlantingSeedAttemptEvent>(OnPlantingSeedAttempt);
    }

    [Dependency] private ISharedAdminLogManager _adminLogger = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private ItemSlotsSystem _itemSlots = default!;
    [Dependency] private PlantTraySystem _plantTray = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

     private EntityQuery<PlantDataComponent> _dataQuery;
     private EntityQuery<PlantTrayComponent> _trayQuery;

    private void OnAfterInteract(Entity<SeedComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || !args.CanReach || !_trayQuery.HasComp(args.Target))
            return;

        var ev = new PlantingSeedAttemptEvent(ent, args.User);
        RaiseLocalEvent(args.Target.Value, ref ev);

        args.Handled = true;
    }

    private void OnPlantAnalyzerAttempt(Entity<SeedComponent> ent, ref PlantAnalyzerAttemptEvent args)
    {
        if (args.Handled)
            return;

        args.PlantData = ent.Comp.PlantData;
        args.PlantProtoId = ent.Comp.PlantProtoId;
        args.Handled = true;
    }

    private void OnPlantingSeedAttempt(Entity<PlantTrayComponent> ent, ref PlantingSeedAttemptEvent args)
    {
        // QueueDel is deferred. Treat a packet spent earlier this tick as consumed.
        if (args.Cancelled || TerminatingOrDeleted(args.Seed.Owner) || EntityManager.IsQueuedForDeletion(args.Seed.Owner))
            return;

        if (_plantTray.HasPlant(ent.AsNullable()))
        {
            _popup.PopupCursor(
                Loc.GetString("plant-component-already-seeded-popup", ("name", MetaData(ent.Owner).EntityName)),
                args.User,
                PopupType.Medium);
            return;
        }

        var plantUid = PredictedSpawnAtPosition(args.Seed.Comp.PlantProtoId, Transform(ent.Owner).Coordinates);
        _botany.ApplyPlantSnapshotData(args.Seed.Comp.PlantData, plantUid, inheritSelectorState: true);

        if (!_dataQuery.TryComp(plantUid, out var plantData))
            return;

        // Mark consumed before any additional interaction callbacks can run.
        QueueDel(args.Seed);

        var name = Loc.GetString(plantData.Name);
        var noun = Loc.GetString(plantData.Noun);
        _popup.PopupCursor(Loc.GetString("plant-component-plant-success-popup",
                ("seedName", name),
                ("seedNoun", noun)),
            args.User);

        if (_itemSlots.TryGetSlot(args.Seed, "paper_label", out var labelSlot))
            _itemSlots.TryEjectToHands(args.Seed, labelSlot, args.User);

        _plantTray.PlantingPlantInTray(ent.Owner, plantUid, args.Seed.Comp.HealthOverride);

        if (plantData.PlantLogImpact != null)
        {
            _adminLogger.Add(LogType.Botany,
                plantData.PlantLogImpact.Value,
                $"{ToPrettyString(args.User):player} planted {Loc.GetString(plantData.Name):seed} at Pos:{Transform(ent.Owner).Coordinates}.");
        }
    }
}
