using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Random.Helpers;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Localization;
using Robust.Shared.Network;
using Robust.Shared.Timing;
using Robust.Shared.Random;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Shared.Botany.Systems;

public sealed partial class SeedExtractorSystem : EntitySystem
{
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedPowerReceiverSystem _powerReceiver = default!;
    [Dependency] private INetManager _net = default!;

    private EntityQuery<ProduceComponent> _produceQuery;

    public override void Initialize()
    {
        base.Initialize();
        _produceQuery = GetEntityQuery<ProduceComponent>();
        SubscribeLocalEvent<SeedExtractorComponent, InteractUsingEvent>(OnInteractUsing);
    }

    private void OnInteractUsing(Entity<SeedExtractorComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !_powerReceiver.IsPowered(ent.Owner) || TerminatingOrDeleted(args.Used) ||
            EntityManager.IsQueuedForDeletion(args.Used) || !_produceQuery.TryComp(args.Used, out var produce) ||
            produce.PlantProtoId is not { } prototype)
            return;

        // Genetics progress is authoritative and not networked. Predict only claiming the
        // interaction, never consumption, count, spawn or pickup; no phantom duplicate seeds.
        if (_net.IsClient)
        {
            args.Handled = true;
            return;
        }

        if (!FreshEnoughForExtraction(args.Used, args.User))
        {
            args.Handled = true;
            return;
        }

        var snapshot = produce.PlantData;
        if (_botany.TryGetPlantComponent<PlantTraitSeedlessComponent>(snapshot, prototype, out _))
        {
            args.Handled = true;
            NoSeeds(args.Used, args.User);
            return;
        }

        if (!_botany.TryGetPlantComponent<PlantDataComponent>(snapshot, prototype, out _))
            return;

        var random = SharedRandomExtensions.PredictedRandom(_timing, GetNetEntity(ent));
        var rolled = random.NextFloat(ent.Comp.BaseSeeds.Min, ent.Comp.BaseSeeds.Max);
        if (!SelectorSeedExtractionRules.TryNativeCount(rolled, out var nativeCount))
            return;
        var query = new PlantSeedExtractionQueryEvent(prototype, nativeCount, nativeCount);
        if (snapshot is { } genetics)
            RaiseLocalEvent(genetics, ref query);
        if (query.PreventExtraction)
        {
            args.Handled = true;
            NoSeeds(args.Used, args.User);
            return;
        }
        if (query.Count < 0 || TerminatingOrDeleted(args.Used) ||
            EntityManager.IsQueuedForDeletion(args.Used) || !_produceQuery.TryComp(args.Used, out var current) ||
            !ReferenceEquals(current, produce) || current.PlantProtoId != prototype || current.PlantData != snapshot)
            return;

        // Recheck the real produce after selector query callbacks, before deletion and any seed spawn.
        if (!FreshEnoughForExtraction(args.Used, args.User))
        {
            args.Handled = true;
            return;
        }

        _popup.PopupCursor(Loc.GetString("seed-extractor-component-interact-message", ("name", args.Used)), args.User);
        QueueDel(args.Used);
        args.Handled = true;

        // The produce was claimed above. Only a stock variant fruit with actual
        // output packets needs a temporary lineage; never reroll a grown snapshot.
        // Every packet clones the same roll, while ordinary stock fruit keep null data.
        var stockLineage = snapshot == null && query.Count > 0
            ? _botany.CreateStockVariantSeedSnapshot(prototype)
            : null;
        var seedSnapshot = snapshot ?? stockLineage;
        try
        {
            var coords = Transform(ent).Coordinates;
            for (var i = 0; i < query.Count; i++)
            {
                if (_botany.TryGetPlantComponent<PlantDataComponent>(seedSnapshot, prototype, out var plantData))
                    _botany.SpawnSeedPacket(plantData, prototype, seedSnapshot, coords, args.User);
            }
        }
        finally
        {
            // Packets own their clones. The temporary lineage is not a new fruit,
            // reusable ingredient or free mutation on the input entity.
            _botany.DeletePlantSnapshot(stockLineage);
        }
    }

    private bool FreshEnoughForExtraction(EntityUid produce,EntityUid user)
    {
        var check=new FoodFreshnessUseAttemptEvent();
        RaiseLocalEvent(produce,ref check);
        if (!check.Cancelled)
            return true;
        _popup.PopupCursor(Loc.GetString("food-freshness-expired"),user,PopupType.SmallCaution);
        return false;
    }

    private void NoSeeds(EntityUid produce, EntityUid user) =>
        _popup.PopupCursor(Loc.GetString("seed-extractor-component-no-seeds", ("name", produce)), user, PopupType.SmallCaution);
}
