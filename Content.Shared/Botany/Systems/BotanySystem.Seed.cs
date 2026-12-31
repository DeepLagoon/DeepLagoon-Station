using System.Diagnostics.CodeAnalysis;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Random;
using JetBrains.Annotations;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Serialization.Manager;

namespace Content.Shared.Botany.Systems;

public sealed partial class BotanySystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private PlantSystem _plant = default!;
    [Dependency] private RandomHelperSystem _randomHelper = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private BotanySnapshotSystem _cloning = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedSolutionContainerSystem _solutionContainer = default!;
    [Dependency] private SharedTransformSystem _transform = default!;


    [Dependency] private ISerializationManager _seedSerialization = default!;

    // A vending-machine seed has no snapshot yet. Copy the prototype's Plant data
    // into a child owned by this packet, leaving the shared prototype untouched.
    public EntityUid? EnsureEditableSeedSnapshot(Entity<SeedComponent> seed)
    {
        if (seed.Comp.PlantData is { } existing)
            return !TerminatingOrDeleted(existing) && Transform(existing).ParentUid == seed.Owner &&
                HasComp<PlantComponent>(existing) ? existing : null;
        if (!TryGetPlantComponent<PlantComponent>(null, seed.Comp.PlantProtoId, out var template))
            return null;
        var uid = EntityManager.CreateEntityUninitialized(null);
        AddComp(uid, _seedSerialization.CreateCopy(template, notNullableOverride: true));
        EntityManager.InitializeAndStartEntity(uid, doMapInit: false);
        _transform.SetParent(uid, seed.Owner);
        seed.Comp.PlantData = uid;
        Dirty(seed);
        return uid;
    }

    private void OnExamined(Entity<SeedComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        // Only a live genetic snapshot owned by this packet may contribute to the
        // phenotype. Missing, invalid and foreign snapshots use the plain prototype.
        var source = ent.Comp.PlantData;
        if (source is { } snapshot && (TerminatingOrDeleted(snapshot) || EntityManager.IsQueuedForDeletion(snapshot) ||
            !HasComp<PlantComponent>(snapshot) || Transform(snapshot).ParentUid != ent.Owner ||
            MetaData(snapshot).EntityPrototype is { } actual && actual.ID != ent.Comp.PlantProtoId.Id))
            source = null;

        if (!TryGetPlantComponent<PlantComponent>(source, ent.Comp.PlantProtoId, out var plant)
            || !TryGetPlantComponent<PlantDataComponent>(source, ent.Comp.PlantProtoId, out var plantData))
            return;

        // Authoritative server query, identical to the analyzer's operational display.
        // On clients the normal examine response replaces the initial native tooltip;
        // never publish temporary growth projections or change the inherited raw genes.
        var operational = source is { } uid
            ? _plant.GetOperationalStats((uid, plant), ent.Comp.PlantProtoId)
            : PlantOperationalStats.Native(plant);

        using (args.PushGroup(nameof(SeedComponent), 1))
        {
            var name = Loc.GetString(plantData.Name);
            args.PushMarkup(Loc.GetString("seed-component-description", ("seedName", name)));
            args.PushMarkup(_plant.GetPlantStateMarkup(ent.Owner, plant, operational));
        }
    }

    private void OnSeedShutdown(Entity<SeedComponent> ent, ref ComponentShutdown args)
    {
        DeletePlantSnapshot(ent.Comp.PlantData);
    }

    private void OnProduceShutdown(Entity<ProduceComponent> ent, ref ComponentShutdown args)
    {
        DeletePlantSnapshot(ent.Comp.PlantData);
    }

    private void OnSwabShutdown(Entity<BotanySwabComponent> ent, ref ComponentShutdown args)
    {
        DeletePlantSnapshot(ent.Comp.PlantData);
    }

    /// <summary>
    /// Tries to get a plant component from a snapshot or prototype.
    /// </summary>
    /// <typeparam name="T">The type of component to get.</typeparam>
    /// <param name="snapshot">The snapshot to get the component from.</param>
    /// <param name="plantProtoId">The prototype ID to get the component from.</param>
    /// <param name="plant">The plant component if found.</param>
    [PublicAPI]
    public bool TryGetPlantComponent<T>(EntityUid? snapshot, EntProtoId? plantProtoId, [NotNullWhen(true)] out T? plant)
        where T : class, IComponent, new()
    {
        plant = null;

        if (snapshot != null && TryComp(snapshot, out plant))
            return true;

        // A complete specimen's missing trait is authoritative, not an
        // invitation to restore the stock trait from the species prototype.
        if (snapshot is { } source && typeof(PlantTraitsComponent).IsAssignableFrom(typeof(T)) &&
            _cloning.HasCompleteGenetics(source))
            return false;

        if (plantProtoId == null)
            return false;

        if (!ProtoMan.TryIndex(plantProtoId.Value, out var proto))
            return false;

        return proto.TryComp(out plant, Factory);
    }

    /// <summary>
    /// Clones a component snapshot of a plant.
    /// </summary>
    /// <param name="source">The entity to clone the snapshot from.</param>
    /// <param name="parent">The entity that should own the snapshot, if any.</param>
    /// <param name="cloneLifecycle">If true, also clone lifecycle state into the snapshot.</param>
    /// <param name="inheritSelectorState">Explicit same-species reproduction, not gene transfer.</param>
    [PublicAPI]
    public EntityUid? ClonePlantSnapshotData(EntityUid source, EntityUid? parent = null, bool cloneLifecycle = false, bool inheritSelectorState = false)
    {

        var snapshot = EntityManager.CreateEntityUninitialized(null);
        _cloning.CloneComponents(source, snapshot, cloneLifecycle, inheritSelectorState);
        EntityManager.InitializeAndStartEntity(snapshot, doMapInit: false);

        if (parent is { } parentUid)
            _transform.SetParent(snapshot, parentUid);

        return snapshot;
    }

    /// <summary>
    /// A stock fruit has no cultivated genetics. When it is actually spent in
    /// a seed extractor, roll one variant for all sibling packets. Copy only
    /// the stock genes that need a snapshot; other genes still use the species
    /// prototype, like an analyzer-edited vending packet. Never change the
    /// fruit's edible solution or mark it as a grown product.
    /// </summary>
    internal EntityUid? CreateStockVariantSeedSnapshot(EntProtoId species)
    {
        if (!TryGetPlantComponent<PlantChemicalsComponent>(null, species, out var recipe) ||
            recipe.VariantOptions.Count == 0 ||
            !TryGetPlantComponent<PlantComponent>(null, species, out var plant))
            return null;

        var snapshot = EntityManager.CreateEntityUninitialized(null);
        try
        {
            AddComp(snapshot, _seedSerialization.CreateCopy(plant, notNullableOverride: true));
            AddComp(snapshot, _seedSerialization.CreateCopy(recipe, notNullableOverride: true));
            EntityManager.InitializeAndStartEntity(snapshot, doMapInit: false);
            EntityManager.System<PlantChemicalsSystem>().EnsureSpeciesVariant(snapshot, species);
            return snapshot;
        }
        catch
        {
            QueueDel(snapshot);
            throw;
        }
    }

    /// <summary>
    /// Deletes a stored plant snapshot, if one exists.
    /// </summary>
    [PublicAPI]
    public void DeletePlantSnapshot(EntityUid? snapshot)
    {
        if (snapshot == null)
            return;

        QueueDel(snapshot.Value);
    }

    /// <summary>
    /// Applies the component data stored in a plant snapshot to a target entity.
    /// </summary>
    /// <param name="snapshot">The snapshot entity to copy component data from.</param>
    /// <param name="target">The entity to apply the snapshot data to.</param>
    /// <param name="cloneLifecycle">If true, also copy lifecycle state.</param>
    /// <param name="inheritSelectorState">Explicit same-species reproduction, not gene transfer.</param>
    [PublicAPI]
    public void ApplyPlantSnapshotData(EntityUid? snapshot, EntityUid target, bool cloneLifecycle = false, bool inheritSelectorState = false)
    {
        if (snapshot == null)
        {
            if (inheritSelectorState && HasComp<PlantSelectorStateComponent>(target))
                RemComp<PlantSelectorStateComponent>(target);
            return;
        }

        _cloning.CloneComponents(snapshot.Value, target, cloneLifecycle, inheritSelectorState);
    }

    /// <summary>
    /// Internal method to spawn a seed packet from a plant component.
    /// </summary>
    /// <param name="plantData">The plant data component to spawn.</param>
    /// <param name="plantProtoId">The plant prototype ID to store in the seed component.</param>
    /// <param name="snapshot">The component snapshot to store in the seed component.</param>
    /// <param name="coords">The coordinates to spawn the seed packet at.</param>
    /// <param name="user">The user who is spawning the seed packet.</param>
    /// <param name="healthOverride">The health override to store in the seed component.</param>
    /// <returns>The spawned seed packet entity.</returns>
    [PublicAPI]
    public EntityUid SpawnSeedPacket(
        PlantDataComponent plantData,
        EntProtoId plantProtoId,
        EntityUid? snapshot,
        EntityCoordinates coords,
        EntityUid user,
        float? healthOverride = null)
    {
        var seedItem = PredictedSpawnAtPosition(plantData.PacketPrototype, coords);
        var seedComp = EnsureComp<SeedComponent>(seedItem);
        seedComp.PlantProtoId = plantProtoId;
        seedComp.PlantData = snapshot.HasValue
            ? ClonePlantSnapshotData(snapshot.Value, parent: seedItem, inheritSelectorState: true)
            : null;
        seedComp.HealthOverride = healthOverride;
        Dirty(seedItem, seedComp);

        var name = Loc.GetString(plantData.Name);
        var noun = Loc.GetString(plantData.Noun);
        _metaData.SetEntityName(seedItem, Loc.GetString("botany-seed-packet-name", ("seedName", name), ("seedNoun", noun)));

        _hands.TryPickupAnyHand(user, seedItem);
        return seedItem;
    }

    /// <summary>
    /// Reverts a planted plant back into a seed packet while preserving its genetics.
    /// </summary>
    [PublicAPI]
    public bool TryRevertPlantToSeed(Entity<PlantComponent?, PlantDataComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp1, ref ent.Comp2, false))
            return false;

        // A soil pass can contain more than one age-reverting reagent. The
        // deferred deletion must already count as consuming this particular plant.
        if (TerminatingOrDeleted(ent.Owner) || EntityManager.IsQueuedForDeletion(ent.Owner) ||
            !_plant.TryGetTray(ent.Owner, out var tray) || tray.Comp.PlantEntity != ent.Owner)
            return false;

        if (!ProtoMan.Resolve(ent.Comp2.PacketPrototype, out var seedProto)
            || !seedProto.TryComp<SeedComponent>(out var seedComp, Factory))
        {
            return false;
        }

        // Claim the source before spawning: event callbacks cannot re-use it.
        _plant.RemovePlant(ent.Owner);
        SpawnSeedPacket(
            ent.Comp2,
            seedComp.PlantProtoId,
            ent.Owner,
            Transform(tray).Coordinates,
            tray.Owner);
        return true;
    }
}
