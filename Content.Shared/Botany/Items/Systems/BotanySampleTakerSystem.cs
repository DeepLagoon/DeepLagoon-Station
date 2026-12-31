using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Random.Helpers;
using Robust.Shared.Network;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Shared.Botany.Items.Systems;

/// <summary>
/// System for taking a sample of a plant.
/// </summary>
public sealed partial class BotanySampleTakerSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        _holderQuery = GetEntityQuery<PlantHolderComponent>();
        _dataQuery = GetEntityQuery<PlantDataComponent>();
        _plantQuery = GetEntityQuery<PlantComponent>();
        SubscribeLocalEvent<BotanySampleTakerComponent, AfterInteractEvent>(OnAfterInteract);
    }

    [Dependency] private INetManager _net = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private PlantHolderSystem _plantHolder = default!;
    [Dependency] private PlantSystem _plant = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

     private EntityQuery<PlantHolderComponent> _holderQuery;
     private EntityQuery<PlantDataComponent> _dataQuery;
     private EntityQuery<PlantComponent> _plantQuery;

    private void OnAfterInteract(Entity<BotanySampleTakerComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Target is not { } target || args.Handled || !args.CanReach || !_plantQuery.TryComp(target, out var plant))
            return;
        args.Handled = true;
        // Prediction must never produce a second packet, wound the plant, or roll its marker.
        if (_net.IsClient || TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target))
            return;

        // Finish the entire veto phase before any damage, seed spawn, pickup or mark.
        // Component iteration order is not a valid way to order validation and mutation.
        var ev = new PlantSampleAttemptEvent(ent, args.User);
        RaiseLocalEvent(target, ref ev);
        if (!ev.Cancelled && !TerminatingOrDeleted(target) && !EntityManager.IsQueuedForDeletion(target) &&
            (!_plant.TryGetTray(target, out var tray) || tray.Comp.PlantEntity == target))
            TakeSample((target, plant), ref ev);
    }

    private void TakeSample(Entity<PlantComponent> ent, ref PlantSampleAttemptEvent args)
    {

        if (!_holderQuery.TryComp(ent.Owner, out var holder)
            || !_dataQuery.TryComp(ent.Owner, out var plantData))
            return;

        if (_plantHolder.IsDead((ent.Owner, holder)))
        {
            _popup.PopupCursor(Loc.GetString("plant-sample-component-dead-plant-popup"), args.User);
            return;
        }

        // Prevent early sampling, unless the plant is fully grown.
        var growthStage = _plant.GetGrowthStageValue(ent.AsNullable(), operational: true);
        if (growthStage < ent.Comp.GrowthStages && growthStage <= args.Sample.Comp.MinSampleStage)
        {
            _popup.PopupCursor(Loc.GetString("plant-sample-component-early-sample-popup"), args.User);
            return;
        }

        var random = SharedRandomExtensions.PredictedRandom(_timing, GetNetEntity(ent));

        // Damage the plant.
        _plantHolder.AdjustsHealth((ent.Owner, holder), -random.NextFloat(args.Sample.Comp.SampleDamage.Min, args.Sample.Comp.SampleDamage.Max));

        // Produce a seed packet snapshot.
        float? healthOverride = holder.ReadyForHarvest ? null : holder.Health;
        var protoId = MetaData(ent.Owner).EntityPrototype!.ID;
        _botany.SpawnSeedPacket(plantData, protoId, ent.Owner, Transform(args.User).Coordinates, args.User, healthOverride);

        var name = Loc.GetString(plantData.Name);
        _popup.PopupCursor(Loc.GetString("plant-sample-component-take-sample-popup", ("seedName", name)), args.User);

        if (random.Prob(args.Sample.Comp.SampleProbability))
            EnsureComp<PlantTraitSampledComponent>(ent.Owner);
    }
}
