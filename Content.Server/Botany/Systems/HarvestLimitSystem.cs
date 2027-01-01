using System.Linq;
using System.Numerics;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Examine;
using Content.Shared.GameTicking;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Popups;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Content.Shared.Botany.Selector.Effects;

namespace Content.Server.Botany.Systems;

[CVarDefs]
public sealed class HarvestCVars
{
    /// <summary>Maximum number of loose grown items per grid. Zero pauses item harvests.</summary>
    public static readonly CVarDef<int> GridLimit = CVarDef.Create("botany.loose_produce_limit", 200, CVar.SERVERONLY);

    /// <summary>Outstanding grown killer tomatoes, including corpses, per grid of origin (map for gridless crops).</summary>
    public static readonly CVarDef<int> KillerTomatoLimit = CVarDef.Create("botany.grown_killer_tomato_limit", 80, CVar.SERVERONLY);
}

/// <summary>Only actual harvests get this marker. A store-bought tomato has the same Produce prototype.</summary>
[RegisterComponent]
public sealed partial class GrownHarvestProductComponent : Component
{
    // Rebuilt on startup, never serialize the grid that happened to hold this item before storage.
    public EntityUid? CountedGrid;
}

/// <summary>
/// Stable identity of a growing region. A GUID, rather than a cross-grid EntityUid reference,
/// lets a saved grid and its exported tomatoes serialize, park, and reload independently.
/// </summary>
[RegisterComponent]
public sealed partial class GrownTomatoOriginComponent : Component
{
    [DataField] public Guid Identity;
}

/// <summary>Only actually harvested killer tomatoes get this marker. Their origin never follows their movement.</summary>
[RegisterComponent]
public sealed partial class GrownKillerTomatoComponent : Component
{
    [DataField] public Guid Origin;
    // The count is reconstructed on startup, never saved.
    public bool Counted;
}

/// <summary>Owned by the living plant, never copied into produce, seeds, or pollen.</summary>
[RegisterComponent]
public sealed partial class PendingHarvestComponent : Component
{
    [DataField] public EntityUid Genetics;
    [DataField] public EntProtoId PlantPrototype;
    [DataField] public HarvestType Repeat;
    // The entire crop, including retries, must use the age-independent history
    // of the living plant when this batch was first formed. Legacy saved batches
    // have unknown history and cannot be assigned a retrospective multiplier.
    [DataField] public int? PriorHarvests;
    // Frozen native tray condition for this entire crop. Null in legacy saves is unknown.
    [DataField] public bool? ModerateToxins;
    // A transferred old-species crop never increments the replacement's history.
    [DataField] public bool CountsTowardCurrentPlant;
    [DataField] public List<EntProtoId> Products = [];
}

public sealed record HarvestMetrics(int Limit, int Loose, int LivePlants, double GrowthMilliseconds,
    long Partial, long Blocked, HarvestGridMetrics[] Grids);

public sealed record HarvestGridMetrics(EntityUid Grid, int Loose, int LivePlants, int Remaining, long Partial, long Blocked);

/// <summary>Enforces a spawn budget only. Movement or lowering the limit never deletes existing goods.</summary>
public sealed partial class HarvestLimitSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantSystem _plants = default!;
    [Dependency] private PlantSelectorEffectiveStatsSystem _selectorEffective = default!;
    [Dependency] private PlantSelectorRipeningSystem _ripening = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    private sealed class GridTotals
    {
        public int Loose;
        public long Partial;
        public long Blocked;
    }

    private readonly Dictionary<EntityUid, GridTotals> _grids = [];
    private static readonly EntProtoId KillerTomato = "MobTomatoKiller";
    // Entries live only while a grown mob or its corpse exists, even after its original grid is deleted.
    private readonly Dictionary<Guid, int> _tomatoes = [];
    private readonly (long Second, TimeSpan Elapsed)[] _growth = new (long, TimeSpan)[10];
    private long _partial;
    private long _blocked;
    public int Limit { get; private set; }
    public int TomatoLimit { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_config, HarvestCVars.GridLimit, value => Limit = Math.Max(0, value), true);
        Subs.CVar(_config, HarvestCVars.KillerTomatoLimit, value => TomatoLimit = Math.Max(0, value), true);
        SubscribeLocalEvent<ProduceComponent, ProduceGrownEvent>(OnProduceGrown);
        SubscribeLocalEvent<ProduceComponent, ComponentStartup>(OnProduceStarted);
        SubscribeLocalEvent<ProduceComponent, MapInitEvent>(OnProduceMapInit);
        SubscribeLocalEvent<GrownKillerTomatoComponent, ComponentStartup>(CountTomato);
        SubscribeLocalEvent<GrownKillerTomatoComponent, ComponentShutdown>(UncountTomato);
        SubscribeLocalEvent<GrownTomatoOriginComponent, GridSplitEvent>(OnOriginSplit);
        SubscribeLocalEvent<GrownHarvestProductComponent, ComponentStartup>(Refresh);
        SubscribeLocalEvent<GrownHarvestProductComponent, EntParentChangedMessage>(Refresh);
        SubscribeLocalEvent<GrownHarvestProductComponent, AnchorStateChangedEvent>(Refresh);
        SubscribeLocalEvent<GrownHarvestProductComponent, EntGotInsertedIntoContainerMessage>(Refresh);
        SubscribeLocalEvent<GrownHarvestProductComponent, EntGotRemovedFromContainerMessage>(Refresh);
        SubscribeLocalEvent<GrownHarvestProductComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<PlantHolderComponent, PlantHarvestBatchEvent>(OnHarvest);
        SubscribeLocalEvent<PendingHarvestComponent, PlantDiedEvent>(OnPlantDied);
        SubscribeLocalEvent<PendingHarvestComponent, ComponentShutdown>(OnPendingShutdown);
        SubscribeLocalEvent<PlantSpeciesChangedEvent>(OnSpeciesChanged);
        SubscribeLocalEvent<PlantHolderComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<PlantTrayComponent, ExamineHarvestEvent>(OnTrayExamined);
        SubscribeLocalEvent<GridRemovalEvent>(args => _grids.Remove(args.EntityUid));
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _grids.Clear();
            _tomatoes.Clear();
            Array.Clear(_growth);
            _partial = _blocked = 0;
        });
        _plants.UpdateMeasured += OnPlantUpdate;
    }

    public override void Shutdown()
    {
        _plants.UpdateMeasured -= OnPlantUpdate;
        base.Shutdown();
    }

    private void OnProduceGrown(Entity<ProduceComponent> ent, ref ProduceGrownEvent args) =>
        MarkGrown(ent, args.SourceRegion);

    private void OnProduceStarted(Entity<ProduceComponent> ent, ref ComponentStartup args) =>
        MarkGrown(ent);

    // Old saved grids may not yet have a resolved grid/map during component startup.
    private void OnProduceMapInit(Entity<ProduceComponent> ent, ref MapInitEvent args)
    {
        if (MetaData(ent).EntityPrototype?.ID == KillerTomato.Id)
            MarkGrown(ent);
    }

    private EntityUid? Region(EntityUid entity) =>
        HasComp<MapGridComponent>(entity) || HasComp<MapComponent>(entity)
            ? entity
            : Transform(entity).GridUid ?? Transform(entity).MapUid;

    private void MarkGrown(Entity<ProduceComponent> ent, EntityUid? source = null)
    {
        // Old saved shuttles predate the markers. Harvested goods have an owned genetics
        // snapshot, whereas prototypes for shops, NPC spawners and decoration only have PlantProtoId.
        if (ent.Comp.PlantData == null)
            return;

        if (MetaData(ent).EntityPrototype?.ID == KillerTomato.Id && HasComp<MobStateComponent>(ent))
        {
            if (TryComp<GrownKillerTomatoComponent>(ent, out var saved) && saved.Origin != Guid.Empty)
                return;

            // Prefer the actual harvesting region, not the position picked by world-coordinate placement.
            // Legacy saves without an origin can only be bound to their current region.
            var region = source is { } origin ? Region(origin) : Region(ent.Owner);
            if (region is not { } current || TerminatingOrDeleted(current))
                return;

            var identity = EnsureComp<GrownTomatoOriginComponent>(current);
            if (identity.Identity == Guid.Empty)
                identity.Identity = Guid.NewGuid();
            var marker = EnsureComp<GrownKillerTomatoComponent>(ent);
            marker.Origin = identity.Identity;
            RegisterTomato(marker);
            return;
        }

        if (HasComp<ItemComponent>(ent) && !HasComp<SeedComponent>(ent) && !HasComp<MobStateComponent>(ent))
            EnsureComp<GrownHarvestProductComponent>(ent);
    }

    // Splitting the original hull cannot create another full production budget.
    // Newly built independent grids still get their own GUID on first harvest.
    private void OnOriginSplit(Entity<GrownTomatoOriginComponent> ent, ref GridSplitEvent args)
    {
        if (ent.Comp.Identity == Guid.Empty)
            return;

        foreach (var grid in args.NewGrids)
            EnsureComp<GrownTomatoOriginComponent>(grid).Identity = ent.Comp.Identity;
    }

    public int OutstandingTomatoes(EntityUid region) =>
        TryComp<GrownTomatoOriginComponent>(region, out var origin)
            ? _tomatoes.GetValueOrDefault(origin.Identity)
            : 0;

    private void CountTomato(Entity<GrownKillerTomatoComponent> ent, ref ComponentStartup args) =>
        RegisterTomato(ent.Comp);

    private void RegisterTomato(GrownKillerTomatoComponent marker)
    {
        if (marker.Counted || marker.Origin == Guid.Empty)
            return;

        _tomatoes[marker.Origin] = _tomatoes.GetValueOrDefault(marker.Origin) + 1;
        marker.Counted = true;
    }

    private void UncountTomato(Entity<GrownKillerTomatoComponent> ent, ref ComponentShutdown args)
    {
        var marker = ent.Comp;
        if (!marker.Counted)
            return;

        marker.Counted = false;
        if (!_tomatoes.TryGetValue(marker.Origin, out var count))
            return;

        if (count <= 1)
            _tomatoes.Remove(marker.Origin);
        else
            _tomatoes[marker.Origin] = count - 1;
    }

    private GridTotals Totals(EntityUid grid)
    {
        if (!_grids.TryGetValue(grid, out var totals))
            _grids.Add(grid, totals = new GridTotals());
        return totals;
    }

    public int LooseOnGrid(EntityUid grid) => _grids.TryGetValue(grid, out var totals) ? totals.Loose : 0;

    private void Refresh<T>(Entity<GrownHarvestProductComponent> ent, ref T args)
    {
        var transform = Transform(ent);
        EntityUid? grid = !transform.Anchored && HasComp<MapGridComponent>(transform.ParentUid) &&
            (MetaData(ent).Flags & MetaDataFlags.InContainer) == 0 ? transform.ParentUid : null;
        if (grid == ent.Comp.CountedGrid)
            return;

        Uncount(ent.Comp);
        if (grid is not { } current)
            return;

        Totals(current).Loose++;
        ent.Comp.CountedGrid = current;
    }

    private void OnShutdown(Entity<GrownHarvestProductComponent> ent, ref ComponentShutdown args) => Uncount(ent.Comp);

    private void Uncount(GrownHarvestProductComponent product)
    {
        if (product.CountedGrid is { } grid && _grids.TryGetValue(grid, out var totals))
            totals.Loose--;
        product.CountedGrid = null;
    }

    private bool OccupiesSlot(EntProtoId product)
    {
        var prototype = ProtoMan.Index(product);
        return prototype.HasComp<ItemComponent>(Factory) && !prototype.HasComp<SeedComponent>(Factory) &&
               !prototype.HasComp<MobStateComponent>(Factory);
    }

    /// <summary>Actual completed batches of this living plant since history tracking began.
    /// No history on seed packets, pollen, produce, or anonymous snapshots.</summary>
    public int? ReadCompletedHarvests(EntityUid plant)
    {
        if (TerminatingOrDeleted(plant) || EntityManager.IsQueuedForDeletion(plant) ||
            !TryComp<PlantHolderComponent>(plant, out var holder) || holder.Dead ||
            !HasComp<PlantDataComponent>(plant) || MetaData(plant).EntityPrototype == null)
            return null;

        return TryComp<PlantHarvestHistoryComponent>(plant, out var history) ? history.KnownCompleted : 0;
    }

    internal float? ReadReadyToxinLevel(EntityUid plant)
    {
        // Only a live, ready plant actually held by this tray can supply an observation.
        if (!TryComp<PlantHolderComponent>(plant, out var holder) || holder.Dead || !holder.ReadyForHarvest ||
            TerminatingOrDeleted(plant) || EntityManager.IsQueuedForDeletion(plant) ||
            MetaData(plant).EntityPrototype == null || !HasComp<PlantToxinsComponent>(plant) ||
            !_plants.TryGetTray(plant, out var tray) || tray.Comp.PlantEntity != plant)
            return null;

        return tray.Comp.ToxinLevel;
    }

    internal bool? ReadModerateToxins(EntityUid plant)
    {
        var level = ReadReadyToxinLevel(plant);
        return level.HasValue ? SelectorStressRules.IsModerate(level, _plants.GetOperationalStats(plant).ToxinsTolerance) : null;
    }

    private void OnHarvest(Entity<PlantHolderComponent> ent, ref PlantHarvestBatchEvent args)
    {
        var grid = Transform(ent).GridUid;
        var automatic = args.User == ent.Owner;
        var pending = CompOrNull<PendingHarvestComponent>(ent);
        // A pending batch can now include tomatoes, which never consume floor slots.
        // Keep the cheap early exit for all-item batches on a permanently full grid.
        if (pending != null && grid is { } full && LooseOnGrid(full) >= Limit &&
            !pending.Products.Contains(KillerTomato))
        {
            args.Remaining = pending.Products.Count;
            ReportShortfall(full, full, automatic, args);
            return;
        }

        // A player standing on the other side of a docking port cannot bypass the grower's quota.
        var dropAt = !automatic && Transform(args.User).GridUid == grid ? args.User : ent.Owner;
        var parent = grid ?? Transform(ent).MapUid;
        if (parent == null)
            return;
        var position = _transform.ToCoordinates(parent.Value, _transform.GetMapCoordinates(dropAt));
        var floor = CompOrNull<MapGridComponent>(grid);
        var slots = grid is { } sourceGrid ? Math.Max(0, Limit - LooseOnGrid(sourceGrid)) : int.MaxValue;
        var tomatoSlots = Math.Max(0, TomatoLimit - OutstandingTomatoes(parent.Value));
        var tomatoBlocked = false;

        var genetics = pending?.Genetics ?? ent.Owner;
        if (!HasComp<PlantComponent>(genetics))
            return;
        EntProtoId source = pending?.PlantPrototype ?? MetaData(ent).EntityPrototype!.ID;
        // A null count on a legacy pending crop is deliberately preserved, not
        // replaced by the current living plant's history.
        var priorHarvests = pending == null ? ReadCompletedHarvests(ent.Owner) : pending.PriorHarvests;
        var moderateToxins = pending?.ModerateToxins;
        List<EntProtoId> products;
        if (pending != null)
        {
            products = pending.Products;
            args.Repeat = pending.Repeat;
        }
        else
        {
            // Selector yield is derived once for a fresh batch. Pending products keep their original count.
            args.Amount = _selectorEffective.GetNewBatchAmount(ent.Owner, source, args.Amount, ent.Comp.YieldMod);
            // Ripe bonus belongs only to this first batch calculation. Existing pending products
            // retain the already rolled count even as the living crop accrues further cycles.
            args.Amount = _ripening.GetNewBatchAmount(ent.Owner, source, args.Amount);
            var choices = Comp<PlantDataComponent>(ent).ProductPrototypes;
            if (choices.Count == 0 || args.Amount <= 0)
                return;
            // Sample once when the first physical product list is formed, even on a full grid.
            // Every retry (including a saved or transferred crop) uses that original condition.
            moderateToxins = ReadModerateToxins(ent.Owner);
            products = new List<EntProtoId>(args.Amount);
            for (var i = 0; i < args.Amount; i++)
                products.Add(_random.Pick(choices));
        }

        // Retain already rolled product types in order. Each product family has an
        // independent budget. Never re-roll a blocked tomato or consume an ordinary item slot.
        var retained = 0;
        for (var i = 0; i < products.Count; i++)
        {
            var product = products[i];
            if (product == KillerTomato)
            {
                if (tomatoSlots == 0)
                {
                    tomatoBlocked = true;
                    products[retained++] = product;
                    continue;
                }

                tomatoSlots--;
            }
            else if (floor != null && OccupiesSlot(product))
            {
                if (slots == 0)
                {
                    products[retained++] = product;
                    continue;
                }

                slots--;
            }

            var offset = new Vector2(_random.NextFloat(-0.25f, 0.25f), _random.NextFloat(-0.25f, 0.25f));
            // Random scatter across the last tile would immediately reparent products to space
            // or an adjacent ship. Keep them on the grower's floor and never reuse a slot mid-batch.
            if (floor != null && _maps.GetTileRef(parent.Value, floor, position.Offset(offset)).Tile.IsEmpty)
                offset = Vector2.Zero;
            _botany.SpawnGrownProduct(genetics, source, product, position, offset, priorHarvests, moderateToxins);
            args.Issued++;
        }

        if (retained == 0)
        {
            // Complete the batch exactly once, after all products were issued.
            // Failed attempts and partially issued crops do not earn another bonus.
            if (args.Issued > 0 && (pending == null || pending.CountsTowardCurrentPlant) &&
                MetaData(ent).EntityPrototype?.ID == source.Id && ReadCompletedHarvests(ent.Owner).HasValue)
                EnsureComp<PlantHarvestHistoryComponent>(ent.Owner).RecordCompleted();
            if (pending != null)
                RemComp<PendingHarvestComponent>(ent.Owner);
            return;
        }

        products.RemoveRange(retained, products.Count - retained);
        args.Remaining = retained;
        if (pending == null)
        {
            pending = AddComp<PendingHarvestComponent>(ent);
            pending.Genetics = _botany.ClonePlantSnapshotData(ent.Owner, ent.Owner, inheritSelectorState: true)!.Value;
            pending.PlantPrototype = source;
            pending.Products = products;
            pending.Repeat = args.Repeat;
            pending.PriorHarvests = priorHarvests;
            pending.ModerateToxins = moderateToxins;
            pending.CountsTowardCurrentPlant = true;
        }

        ReportShortfall(grid, parent.Value, automatic, args, tomatoBlocked);
    }

    private void ReportShortfall(EntityUid? grid, EntityUid region, bool automatic, PlantHarvestBatchEvent args,
        bool tomatoBlocked = false)
    {
        var totals = grid is { } current ? Totals(current) : null;
        if (args.Issued == 0)
        {
            _blocked++;
            if (totals != null)
                totals.Blocked++;
        }
        else
        {
            _partial++;
            if (totals != null)
                totals.Partial++;
        }

        if (!automatic)
        {
            var key = tomatoBlocked ? "botany-grown-tomato-blocked"
                : args.Issued == 0 ? "botany-grid-harvest-blocked" : "botany-grid-harvest-partial";
            _popup.PopupCursor(Loc.GetString(key, ("issued", args.Issued), ("remaining", args.Remaining),
                ("count", tomatoBlocked ? OutstandingTomatoes(region) : totals?.Loose ?? 0),
                ("limit", tomatoBlocked ? TomatoLimit : Limit)), args.User, PopupType.Medium);
        }
    }

    private void OnPlantDied(Entity<PendingHarvestComponent> ent, ref PlantDiedEvent args) =>
        RemComp<PendingHarvestComponent>(ent.Owner);

    private void OnPendingShutdown(Entity<PendingHarvestComponent> ent, ref ComponentShutdown args)
    {
        // Deleting/uprooting a plant recursively deletes its child. A species change transfers
        // the same child to its successor before removing this component from the old plant.
        if (!TerminatingOrDeleted(ent.Owner) &&
            TryComp(ent.Comp.Genetics, out TransformComponent? genetics) && genetics.ParentUid == ent.Owner)
            _botany.DeletePlantSnapshot(ent.Comp.Genetics);
    }

    private void OnSpeciesChanged(ref PlantSpeciesChangedEvent args)
    {
        if (!args.PreservePendingHarvest || !TryComp<PendingHarvestComponent>(args.OldPlant, out var previous))
            return;
        var next = EnsureComp<PendingHarvestComponent>(args.NewPlant);
        next.Genetics = previous.Genetics;
        next.PlantPrototype = previous.PlantPrototype;
        next.Products = previous.Products;
        next.Repeat = previous.Repeat;
        next.PriorHarvests = previous.PriorHarvests;
        next.ModerateToxins = previous.ModerateToxins;
        next.CountsTowardCurrentPlant = false;
        _transform.SetParent(next.Genetics, args.NewPlant);
        RemComp<PendingHarvestComponent>(args.OldPlant);
    }

    private void OnExamined(Entity<PlantHolderComponent> ent, ref ExaminedEvent args) =>
        Describe(ent.Owner, ent.Owner, args);

    private void OnTrayExamined(Entity<PlantTrayComponent> ent, ref ExamineHarvestEvent args) =>
        Describe(ent.Owner, ent.Comp.PlantEntity, args.Examine);

    private void Describe(EntityUid inspected, EntityUid? plant, ExaminedEvent examine)
    {
        if (!examine.IsInDetailsRange)
            return;

        var pending = CompOrNull<PendingHarvestComponent>(plant);
        var remaining = pending?.Products.Count ?? 0;
        if (Transform(inspected).GridUid is { } grid)
            examine.PushMarkup(Loc.GetString("botany-grid-harvest-examine",
                ("count", LooseOnGrid(grid)), ("limit", Limit), ("remaining", remaining)));

        // Self-harvesting plants have no collecting user for the blocked popup.
        // Explain an actual blocked crop without exposing a routine technical counter.
        if (pending?.Products.Contains(KillerTomato) == true && Region(inspected) is { } region &&
            OutstandingTomatoes(region) >= TomatoLimit)
            examine.PushMarkup(Loc.GetString("botany-grown-tomato-examine"));
    }

    private void OnPlantUpdate(TimeSpan elapsed)
    {
        var now = (long) _timing.CurTime.TotalSeconds;
        ref var bucket = ref _growth[now % _growth.Length];
        if (bucket.Second != now)
            bucket = (now, TimeSpan.Zero);
        bucket.Elapsed += elapsed;
    }

    /// <summary>Only diagnostics enumerate live plants. Harvest attempts use the event-maintained counts.</summary>
    public HarvestMetrics GetMetrics(int top = 10)
    {
        var live = 0;
        var plants = new Dictionary<EntityUid, (int Live, int Remaining)>();
        var query = EntityQueryEnumerator<PlantHolderComponent, PlantDataComponent>();
        while (query.MoveNext(out var uid, out var holder, out _))
        {
            if (holder.Dead || EntityManager.IsQueuedForDeletion(uid))
                continue;
            live++;
            if (Transform(uid).GridUid is not { } grid)
                continue;
            var counts = plants.GetValueOrDefault(grid);
            counts.Live++;
            counts.Remaining += CompOrNull<PendingHarvestComponent>(uid)?.Products.Count ?? 0;
            plants[grid] = counts;
        }

        var now = (long) _timing.CurTime.TotalSeconds;
        var ms = _growth.Where(b => b.Second <= now && now - b.Second < _growth.Length)
            .Sum(b => b.Elapsed.TotalMilliseconds);
        var rows = _grids.Keys.Union(plants.Keys).Select(grid =>
        {
            var counts = plants.GetValueOrDefault(grid);
            var totals = _grids.GetValueOrDefault(grid);
            return new HarvestGridMetrics(grid, totals?.Loose ?? 0, counts.Live, counts.Remaining,
                totals?.Partial ?? 0, totals?.Blocked ?? 0);
        }).Where(row => row.LivePlants > 0 || row.Loose > 0)
            .OrderByDescending(row => row.Loose).ThenByDescending(row => row.LivePlants)
            .Take(Math.Max(0, top)).ToArray();
        return new HarvestMetrics(Limit, _grids.Values.Sum(g => g.Loose), live, ms, _partial, _blocked, rows);
    }
}
