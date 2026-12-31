using System.IO;
using System.Linq;
using System.Numerics;
using System.Diagnostics;
using System.Threading.Tasks;
using Content.Server._Crescent.Hardpoint;
using Content.Server._NF.Power.EntitySystems;
using Content.Server.Construction;
using Content.Server.Construction.Components;
using Content.Server.DeviceLinking.Systems;
using Content.Server.DeviceNetwork.Systems;
using Content.Server.Power.Generator;
using Content.Server.Research.Systems;
using Content.Server.Salvage;
using Content.Server.Ame.Components;
using Content.Server.Ame.EntitySystems;
using Content.Server.Lathe;
using Content.Server.Materials;
using Content.Server.Storage.Components;
using Content.Server.Xenoarchaeology.Equipment.Components;
using Content.Server.Xenoarchaeology.Equipment.Systems;
using Content.Server._Mono.FireControl;
using Content.Shared.Lathe;
using Content.Shared.Materials;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._DeepLagoon.Construction;
using Content.Shared._DeepLagoon.ShuttleParking;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Construction.Components;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.Ghost;
using Content.Shared.Mind.Components;
using Content.Shared.Item;
using Content.Shared.Power.Generator;
using Content.Shared.Research.Components;
using Content.Shared.Storage;
using Content.Shared.Storage.Components;
using Content.Shared.Tag;
using Content.Shared.Stacks;
using Content.Shared.Whitelist;
using Robust.Shared.Audio.Components;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;
using Robust.Shared.Player;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Content.Server._DeepLagoon.ShuttleParking;

public sealed partial class ParkingSystem
{
    private const int ExclusionPreviewLimit = 500;

    [Dependency] private IDependencyCollection _dependencies = default!;
    [Dependency] private IComponentFactory _components = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private HardpointSystem _hardpoints = default!;
    [Dependency] private ConstructionSystem _construction = default!;
    [Dependency] private UpgradePowerSystem _upgradePower = default!;
    [Dependency] private GeneratorSystem _generators = default!;
    [Dependency] private DeviceLinkSystem _deviceLinks = default!;
    [Dependency] private DeviceNetworkSystem _deviceNetwork = default!;
    [Dependency] private ResearchSystem _research = default!;
    [Dependency] private SalvageSystem _salvage = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    private static readonly HashSet<string> TransientComponents =
    [
        "ShuttleDeed", "ShipGuestAccess", "ShipOwnership", "StationMember", "LinkedLifecycleGridParent",
        "LinkedLifecycleGridChild", "ShipShielded", "FireControlGrid",
    ];
    private static readonly HashSet<string> MeleeWeaponRoots =
    [
        "BaseKnife", "BaseSword", "BaseMeleeWeaponEnergy", "BaseWeaponCrusher", "Spear", "Sledgehammer",
        "Mjollnir", "SingularityHammer", "BaseBallBat", "FireAxe", "CaneBlade", "ArmBlade", "Stunbaton",
        "Stunprod", "RitualDagger", "EldritchBlade", "UnholyHalberd", "Gohei", "Chainsaw",
    ];
    private bool HasNamed(EntityUid entity, string name) => _components.TryGetRegistration(name, out var type) && EntityManager.HasComponent(entity, type.Type);
    internal bool IsOriginal(EntityUid entity, EntityUid grid)
    {
        return TryComp<ParkingShuttleComponent>(grid, out var ship)
            && TryComp<ParkingOriginalComponent>(entity, out var original) && original.Shuttle == ship.Identity
            && ship.OriginalItems.TryGetValue(original.Identity, out var registered) && registered == entity;
    }
    private bool IsParkingAudio(EntityUid entity) => HasComp<AudioComponent>(entity)
        || MetaData(entity).EntityPrototype?.ID == "Audio";

    private bool IsSnapshotEntity(EntityUid entity) => !IsParkingAudio(entity)
        && MetaData(entity).EntityPrototype is not { MapSavable: false } && !HasComp<ShipShieldComponent>(entity);

    private bool IsInstalledEquipment(EntityUid entity, EntityUid grid)
    {
        var transform = Transform(entity);
        if (transform.ParentUid == grid && transform.Anchored &&
            TryComp<HardpointAnchorableOnlyComponent>(entity, out var weapon) && weapon.anchoredTo is { } mount &&
            TryComp<HardpointComponent>(mount, out var hardpoint) && hardpoint.anchoring == entity)
            return Transform(mount).GridUid == grid && Transform(mount).Anchored;

        // These ship guns install directly on the hull. Keep checking their ammunition separately.
        if (transform.ParentUid == grid && transform.Anchored &&
            Prototype(entity)?.ID is "ShuttleGunKinetic" or "WeaponTurretSandbox" &&
            HasComp<FireControllableComponent>(entity) && !HasComp<HardpointAnchorableOnlyComponent>(entity) &&
            !HasComp<ItemComponent>(entity) && !HasNamed(entity, "Contraband"))
            return true;

        // Machine boards and required parts may be prohibited as loose cargo. Keep them
        // installed, including the freshly spawned parts of a downgraded shield generator.
        var parent = transform.ParentUid;
        return (TryComp<MachineComponent>(parent, out var machine) &&
                (machine.BoardContainer.Contains(entity) || IsInstalledRequiredPart(entity, machine))) ||
               (HasComp<ComputerComponent>(parent) && _containers.TryGetContainer(parent, "board", out var board) && board.Contains(entity));
    }

    private bool IsInstalledRequiredPart(EntityUid entity, MachineComponent machine)
    {
        if (!machine.PartContainer.Contains(entity)) return false;
        if (IsInstalledStockMaterial(entity, machine)) return true;
        var parts = machine.PartContainer.ContainedEntities;
        foreach (var board in machine.BoardContainer.ContainedEntities)
        {
            if (!TryComp<MachineBoardComponent>(board, out var requirements)) continue;
            if (TryComp<MachinePartComponent>(entity, out var part) && requirements.Requirements.TryGetValue(part.PartType, out var amount) &&
                parts.Count(uid => TryComp<MachinePartComponent>(uid, out var installed) && installed.PartType == part.PartType) <= amount)
                return true;
            foreach (var (name, info) in requirements.ComponentRequirements)
                if (HasNamed(entity, name) && parts.Count(uid => HasNamed(uid, name)) <= info.Amount)
                    return true;
            foreach (var (tag, info) in requirements.TagRequirements)
                if (_tags.HasTag(entity, tag) && parts.Count(uid => _tags.HasTag(uid, tag)) <= info.Amount)
                    return true;
        }
        return false;
    }

    private bool IsInstalledStockMaterial(EntityUid entity, MachineComponent machine)
    {
        if (!machine.PartContainer.Contains(entity) || !TryComp<StackComponent>(entity, out var stack) ||
            stack.Unlimited || stack.Count <= 0 || Prototype(entity) is not { } prototype)
            return false;

        foreach (var board in machine.BoardContainer.ContainedEntities)
        {
            if (!TryComp<MachineBoardComponent>(board, out var requirements) ||
                !requirements.StackRequirements.TryGetValue(stack.StackTypeId, out var required) ||
                _prototypes.Index(stack.StackTypeId).Spawn.Id != prototype.ID)
                continue;

            // A parts container is not general cargo storage. Accept only the board's stock
            // stack prototype and required quantity; independently filter all descendants.
            var total = machine.PartContainer.ContainedEntities
                .Where(part => TryComp<StackComponent>(part, out var other) && other.StackTypeId == stack.StackTypeId)
                .Sum(part => (long) Comp<StackComponent>(part).Count);
            return total <= required;
        }
        return false;
    }

    private bool Prohibited(EntityUid entity, EntityUid grid)
    {
        if (HasNamed(entity, "Mech") || HasNamed(entity, "Store") || HasNamed(entity, "GhostRoleMobSpawner") ||
            HasNamed(entity, "OverwatchConsole")) return true;
        if (IsInstalledEquipment(entity, grid)) return false;
        if (HasNamed(entity, "Gun") || HasNamed(entity, "Contraband")) return true;
        if (!HasComp<ItemComponent>(entity)) return false;
        if (_prototypes.Index<EntityPrototype>("SafetyDepositBoxSmall").TryComp<StorageComponent>(out var safe, _components)
            && _whitelist.IsBlacklistPass(safe.Blacklist, entity)) return true;
        if (HasNamed(entity, "PressureProtection") || HasNamed(entity, "Implanter") || HasNamed(entity, "Uplink") || HasNamed(entity, "WeaponCaseInsertable")
            || HasNamed(entity, "Explosive") || HasNamed(entity, "ProjectileGrenade")) return true;
        // Generic tools also have MeleeWeapon; identify dedicated melee weapons by their prototype families.
        if (HasNamed(entity, "MeleeWeapon") && MetaData(entity).EntityPrototype is { } prototype
            && _prototypes.EnumerateAllParents<EntityPrototype>(prototype.ID, includeSelf: true)
                .Any(parent => MeleeWeaponRoots.Contains(parent.id) || parent.id.StartsWith("Weapon", StringComparison.Ordinal)
                    || parent.id.StartsWith("BaseWeapon", StringComparison.Ordinal))) return true;
        return false;
    }
    public List<EntityUid> ExcludedEntities(EntityUid grid)
    {
        var excluded = new HashSet<EntityUid>();
        foreach (var entity in Descendants(grid, entity => IsParkingAudio(entity) || IsParkingOccupant(entity)
                     || HasComp<GhostComponent>(entity) || HasComp<ShipShieldComponent>(entity)).Skip(1))
        {
            if (MetaData(entity).EntityPrototype is { MapSavable: false })
            {
                excluded.Add(entity);
                continue;
            }
            if (IsOriginal(entity, grid)) continue;
            var parent = Transform(entity).ParentUid;
            var depth = 0;
            var inherited = false;
            while (parent.IsValid() && parent != grid)
            {
                inherited |= excluded.Contains(parent);
                if (HasNamed(parent, "Storage") || HasNamed(parent, "EntityStorage")) depth++;
                parent = Transform(parent).ParentUid;
            }
            if (inherited || depth >= 2 || Prohibited(entity, grid)) excluded.Add(entity);
        }
        return excluded.ToList();
    }
    private string ReviewHash(EntityUid grid)
    {
        var excluded = ExcludedEntities(grid);
        return ParkingStore.Hash(GetCategory(grid) + ":" + string.Join('|', excluded.OrderBy(e => e.ToString()).Select(e => e + ":" + Name(e))));
    }

    private List<string> ExclusionPreview(EntityUid grid)
    {
        var excluded = ExcludedEntities(grid);
        var groups = excluded.GroupBy(entity => Name(entity)).ToList();
        var preview = groups.Take(ExclusionPreviewLimit).Select(group =>
            group.Count() > 1 ? $"{group.Key} × {group.Count()}" : group.Key).ToList();
        if (groups.Count > ExclusionPreviewLimit)
            preview.Add($"Других предметов к продаже: {groups.Skip(ExclusionPreviewLimit).Sum(group => group.Count())}.");
        var sale = PreviewStorageSale(grid);
        preview.Add($"При переносе в следующую смену содержимое хранилищ материалов будет продано за {sale.Materials:0.##} кредитов; технологии — за {sale.Research:0.##}.");
        preview.Add("В следующей смене при выкупе можно выбрать сброс улучшений машин и щита или их полное сохранение.");
        if (sale.UnpricedResearch > 0)
            preview.Add($"Знания без определённого эквивалента диска будут сброшены без выплаты: {sale.UnpricedResearch}.");
        return preview;
    }

    private void ValidateStorage(Context context, EntityUid grid, Guid slot)
    {
        CheckVoucherParkingAllowed(grid);
        ValidateParkingOrigin(context.Actor, Comp<ParkingShuttleComponent>(grid));
        CheckNotInFtl(grid);
        if (!Comp<ParkingShuttleComponent>(grid).Parked) CheckDocked(context.Console, grid);
        var target = _store.Slot(context.Session.UserId.UserId, slot);
        if (target.Ship != null || target.Phase != "empty" || GetCategory(grid) > target.Category) throw new InvalidOperationException("Нужно свободное место подходящей категории.");
        ParkingRules.RedemptionPrice(Comp<ParkingShuttleComponent>(grid).OriginalPrice);
    }
    private void PrepareReview(Context context, Guid slot)
    {
        var grid = OwnedShip(context) ?? throw new InvalidOperationException("На ID-карте нет вашего шаттла.");
        ValidateStorage(context, grid, slot);
        _reviews[context.Session.UserId.UserId] = new(Guid.NewGuid(), slot, grid, ReviewHash(grid), _timing.RealTime + TimeSpan.FromMinutes(2));
    }
    private sealed record SnapshotWrite(string Data, Dictionary<int, EntityUid> Written, HashSet<EntityUid> Omitted, Guid[]? RecoveryAssets = null,
        Dictionary<EntityUid, Robust.Shared.Timing.GameTick>? Revisions = null, Reconstruction.ItemManifest? Manifest = null);

    public string SerializeSnapshot(EntityUid grid) => SerializeSnapshot(grid, recover: false).Data;

    private SnapshotWrite SerializeSnapshot(EntityUid grid, bool recover) => SerializeSnapshotSteps(grid, recover, false).Last()!;

    private IEnumerable<SnapshotWrite?> SerializeSnapshotSteps(EntityUid grid, bool recover, bool backgroundEncode, bool idleParking = false)
        => WriteSnapshotSteps(grid, recover, backgroundEncode, idleParking, includeRuntime: idleParking);

    private IEnumerable<SnapshotWrite?> WriteSnapshotSteps(EntityUid grid, bool recover, bool backgroundEncode,
        bool idleParking, bool includeRuntime)
    {
        CheckVoucherParkingAllowed(grid);
        _savePhase = "collect_entities";
        var collected = new List<EntityUid>();
        var revisions = idleParking ? new Dictionary<EntityUid, Robust.Shared.Timing.GameTick>() : null;
        var writerTypes = new HashSet<Type>();
        foreach (var entity in Descendants(grid, IsParkingAudio))
        {
            if (includeRuntime && entity != grid && (HasComp<ActorComponent>(entity) ||
                IsParkingOccupant(entity) || HasComp<Content.Server._NF.Bank.BankCharacterComponent>(entity) || HasComp<MapGridComponent>(entity)))
                throw new InvalidOperationException("На парковке обнаружен пассажир или связанный корпус; снимок отложен.");
            collected.Add(entity);
            if (revisions != null) revisions.Add(entity, MetaData(entity).EntityLastModifiedTick);
            if (idleParking && backgroundEncode)
                foreach (var component in AllComps(entity)) writerTypes.Add(component.GetType());
            if (idleParking && collected.Count % 16 == 0) yield return null;
        }
        var descendants = collected.ToArray();
#if DEEPLAGOON_ENGINE_INCREMENTAL_SNAPSHOTS
        // A round-end capture runs to completion on the game thread. The engine's
        // writer preparation resumes on that thread, so only wait for it across ticks.
        if (idleParking && backgroundEncode)
        {
            var preparation = ((SerializationManager)_dependencies.Resolve<ISerializationManager>()).PrepareWritersAsync(writerTypes);
            _ = preparation.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            while (!preparation.IsCompleted) yield return null;
            preparation.GetAwaiter().GetResult();
        }
#endif
        if (descendants.Length > 100000) throw new InvalidOperationException("Слишком много объектов для сохранения шаттла.");
        var skipped = new HashSet<EntityUid>();
        var collectedCount = 0;
        foreach (var entity in descendants)
        {
            // Copies for same-round recall include runtime cargo.
            // Preserve loose runtime items too; only audio/shield visuals are rebuilt.
            if (!IsSnapshotEntity(entity) && !(includeRuntime && !IsParkingAudio(entity) &&
                !HasComp<ShipShieldComponent>(entity) && MetaData(entity).EntityPrototype is { MapSavable: false })) skipped.Add(entity);
            if (idleParking && ++collectedCount % 16 == 0) yield return null;
        }
        if (skipped.Count != 0 && !includeRuntime) DetachOriginalSurvivors(grid, skipped);
        var inside = new HashSet<EntityUid>();
        collectedCount = 0;
        foreach (var entity in descendants)
        {
            if (!skipped.Contains(entity) && !HasExcludedParent(entity, skipped, grid)) inside.Add(entity);
            if (idleParking && ++collectedCount % 16 == 0) yield return null;
        }
        HashSet<EntityUid> roots = [grid];
        RaiseLocalEvent(new BeforeSerializationEvent(roots, [Transform(grid).MapID], FileCategory.Grid));
        var ship = Comp<ParkingShuttleComponent>(grid);
        var originals = ship.OriginalItems;
        var expeditionPolicy = ship.ExpeditionsEnabled;
        var expeditionCooldown = ship.ExpeditionCooldown;
        var expeditionNextOffer = ship.ExpeditionNextOffer;
        var omitted = new HashSet<EntityUid>();
        var repairReferences = new List<(ShipRepairEntitySpecifier Specifier, NetEntity Entity)>();
        EntitySerializer serializer;
        for (var attempt = 0; ; attempt++)
        {
            if (attempt >= MaximumSnapshotAttempts) throw new InvalidDataException("Снимок не стабилизировался после четырёх попыток; исходный шаттл сохранён.");
            serializer = new EntitySerializer(_dependencies, new SerializationOptions
            {
                Category = FileCategory.Grid,
                MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
                ErrorOnOrphan = false,
                EntityExceptionBehaviour = recover ? EntityExceptionBehaviour.IgnoreEntityAndChildren : EntityExceptionBehaviour.Rethrow,
            });
            serializer.OnIsSerializeable += (Entity<MetaDataComponent> entity, ref bool serializable) => serializable &= inside.Contains(entity.Owner);
            // Reserve all references first, then use the engine's single-entity API.
            // Never leave temporary component/link substitutions installed across a yield.
            var eligible = new HashSet<EntityUid>();
            foreach (var entity in Descendants(grid, entity => !inside.Contains(entity) || !includeRuntime && !serializer.IsSerializable(entity)))
            {
                if (includeRuntime ? inside.Contains(entity) : serializer.IsSerializable(entity)) eligible.Add(entity);
                if (idleParking && eligible.Count % 16 == 0) yield return null;
            }
            if (idleParking)
            {
                foreach (var entity in eligible)
                {
                    serializer.ReserveYamlIds([entity]);
                    yield return null;
                }
            }
            else serializer.ReserveYamlIds(eligible);
#if DEEPLAGOON_ENGINE_INCREMENTAL_SNAPSHOTS
            if (idleParking)
            {
                foreach (var _ in serializer.PrepareGridComponentSteps(grid)) yield return null;
                foreach (var _ in serializer.PrepareComponentSteps(grid, "ParkingShuttle", context => PrepareFreeParkingShip(grid, ship, inside, context)))
                    yield return null;
                if (TryComp<ShipRepairDataComponent>(grid, out var blueprint))
                    foreach (var _ in serializer.PrepareComponentSteps(grid, "ShipRepairData", context => PrepareFreeParkingRepair(blueprint, inside, context)))
                        yield return null;
            }
#endif
            var ordered = eligible.ToArray();
            for (var start = 0; start < ordered.Length;)
            {
                _savePhase = "serialize_entities";
                var batch = new List<EntityUid>();
                // One complete entity can exceed the time target. Never split a component.
                do
                {
                    batch.Add(ordered[start++]);
                } while (start < ordered.Length && batch.Count < (idleParking ? 1 : SnapshotEntitiesPerStep));
                var processed = 0;
                var clock = Stopwatch.StartNew();
                try
                {
                    // Repair blueprints intentionally outlive destroyed pieces. Their optional live-entity
                    // reference must not force serialization of a deleted object or another grid.
                    foreach (var entity in batch)
                    {
                        if (idleParking) continue; // Chunked repair override has already filtered external references.
                        if (!TryComp<ShipRepairDataComponent>(entity, out var repair))
                            continue;
                        foreach (var specifier in repair.Chunks.Values.SelectMany(chunk => chunk.Entities.Values))
                        {
                            if (specifier.OriginalEntity is not { } net)
                                continue;
                            if (TryGetEntity(net, out var original) && original is { } uid && inside.Contains(uid))
                                continue;
                            repairReferences.Add((specifier, net));
                            specifier.OriginalEntity = null;
                        }
                    }
                    // Items removed from the ship, or deleted since purchase, are not part of this snapshot.
                    if (batch.Contains(grid) && !idleParking)
                    {
                        ship.OriginalItems = originals.Where(pair => inside.Contains(pair.Value)).ToDictionary();
                        ship.ResearchConnections = inside.Where(HasComp<ResearchClientComponent>).ToDictionary(entity => entity,
                            entity => _research.TryGetClientServer(entity, out var server, out _) && inside.Contains(server.Value) ? server : null);
                        var expeditions = _salvage.GridExpeditionSettings(grid);
                        ship.ExpeditionsEnabled = expeditions.Enabled;
                        ship.ExpeditionCooldown = expeditions.Cooldown;
                        ship.ExpeditionNextOffer = expeditions.NextOffer;
                    }
                    _deviceLinks.SerializeInternalLinks(inside, () =>
                    {
                        foreach (var entity in batch)
                        {
                            if (!serializer.ErroringEntities.Contains(entity))
                            {
                                if (includeRuntime && MetaData(entity).EntityPrototype is { MapSavable: false }) serializer.SerializeRuntimeEntity(entity, inside);
                                else serializer.SerializeEntity(entity);
                            }
                            processed++;
                            if (backgroundEncode && clock.Elapsed.TotalMilliseconds >= (idleParking ? .25 : SnapshotStepBudgetMilliseconds)) break;
                        }
                    }, batch);
                }
                finally
                {
                    foreach (var (specifier, reference) in repairReferences)
                        specifier.OriginalEntity = reference;
                    repairReferences.Clear();
                    ship.OriginalItems = originals;
                    ship.ResearchConnections = null;
                    ship.ExpeditionsEnabled = expeditionPolicy;
                    ship.ExpeditionCooldown = expeditionCooldown;
                    ship.ExpeditionNextOffer = expeditionNextOffer;
                }

                start -= batch.Count - processed;
                // The driver advances one batch per simulation update.
                yield return null;
            }

            if (includeRuntime && serializer.EntityData.Count != inside.Count)
                throw new InvalidDataException("Неполный снимок парковки; исходный шаттл сохранён.");
            if (serializer.ErroringEntities.Count == 0)
                break;
            if (serializer.ErroringEntities.Contains(grid))
                throw new InvalidDataException("Не удалось сохранить данные корпуса шаттла.");

            // Reserve IDs again with the failing subtrees excluded so references and container contents are consistent.
            omitted.UnionWith(serializer.ErroringEntities.Where(inside.Contains));
            inside.ExceptWith(serializer.ErroringEntities);
        }
        var recoveryAssets = new HashSet<Guid>();
        var manifest = includeRuntime ? _items.BeginManifest() : null;
        foreach (var entity in serializer.EntityData.Values)
        {
            if (manifest != null)
                _items.Remember(manifest, serializer.YamlUidMap[entity.Uid], entity.Uid);
            if (idleParking && TryComp<Content.Server._DeepLagoon.CrashRecovery.RecoveryIdentityComponent>(entity.Uid, out var recovery))
                recoveryAssets.Add(recovery.Identity);
            if (!entity.Node.TryGet<SequenceDataNode>("components", out var components)) continue;
            foreach (var component in components.Cast<MappingDataNode>().ToArray())
            {
                var type = component.Get<ValueDataNode>("type").Value;
                if (TransientComponents.Contains(type))
                    components.Remove(component);
                else if (type == "ContainerContainer" && component.TryGet<MappingDataNode>("containers", out var containers))
                {
                    foreach (var container in containers.Values.Cast<MappingDataNode>())
                        if (container.TryGet<SequenceDataNode>("ents", out var contents))
                            foreach (var entry in contents.Cast<ValueDataNode>().Where(entry => entry.Value == "invalid").ToArray())
                                contents.Remove(entry);
                }
            }
            if (idleParking) yield return null;
        }
        MappingDataNode data;
        if (idleParking && backgroundEncode)
        {
            // Resolve live registries on the simulation thread, then assemble only
            // this serializer's owned, immutable entity nodes on the disk worker.
            var metadata = serializer.WriteMetadata();
            var tilemap = serializer.WriteTileMap();
            var maps = serializer.WriteIds(serializer.Maps);
            var grids = serializer.WriteIds(serializer.Grids);
            var orphans = serializer.WriteIds(serializer.Orphans);
            var nullspace = serializer.WriteIds(serializer.Nullspace);
            var assemble = Task.Run(() => new MappingDataNode
            {
                { "meta", metadata }, { "maps", maps }, { "grids", grids }, { "orphans", orphans },
                { "nullspace", nullspace }, { "tilemap", tilemap }, { "entities", serializer.WriteEntitySection() },
            });
            while (!assemble.IsCompleted) yield return null;
            data = assemble.GetAwaiter().GetResult();
        }
        else data = serializer.Write();
        RaiseLocalEvent(new AfterSerializationEvent(roots, data, FileCategory.Grid));
        _savePhase = "encode_yaml";
        string Encode()
        {
            using var writer = new StringWriter();
            new YamlStream { new YamlDocument(data.ToYaml()) }.Save(new YamlMappingFix(new Emitter(writer)), false);
            var value = writer.ToString();
            if (value.Length > 32_000_000) throw new InvalidOperationException("Снимок шаттла превышает допустимый размер.");
            return value;
        }
        string result;
        if (backgroundEncode)
        {
            var encoding = Task.Run(Encode);
            // Observe failures even if a round cancellation disposes this iterator.
            _ = encoding.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            while (!encoding.IsCompleted) yield return null;
            result = encoding.GetAwaiter().GetResult();
        }
        else result = Encode();
        yield return new(result, recover || includeRuntime && !idleParking ? serializer.EntityData.ToDictionary(pair => pair.Key, pair => pair.Value.Uid) : [], omitted,
            idleParking ? recoveryAssets.ToArray() : null, revisions, manifest);
    }
    public EntityUid LoadSnapshot(string snapshot) => LoadSnapshot(snapshot, connectDevices: true);

    private EntityUid LoadSnapshot(string snapshot, bool connectDevices, bool trackEntities = false)
    {
        if (_staging == null || !Exists(_staging.Value))
        {
            _staging = _map.CreateMap(out var id);
            EnsureComp<ParkingStagingSnapshotComponent>(_staging.Value);
            EnsureComp<Content.Shared._DeepLagoon.Apartments.ApartmentIsolationComponent>(_staging.Value);
            _map.SetPaused(id, true);
        }
        using var reader = new StringReader(snapshot);
        if (!_loader.TryLoadGrid(Comp<MapComponent>(_staging.Value).MapId, reader, "stored shuttle", out var grid,
                new DeserializationOptions { LogInvalidEntities = false, StoreYamlUids = trackEntities }))
            throw new InvalidDataException("Не удалось загрузить снимок шаттла.");
        var restored = grid.Value.Owner;
        EnsureComp<ParkingStagingSnapshotComponent>(restored);
        try
        {
            RestoreSnapshotEquipment(restored, connectDevices);
            EntityManager.System<Content.Server._Mono.ShipRepair.ShipRepairLineageSystem>().PurgeObsolete(restored);
            return restored;
        }
        catch
        {
            Del(restored);
            throw;
        }
    }

    private void RestoreSnapshotEquipment(EntityUid grid, bool connectDevices)
    {
        foreach (var _ in RestoreSnapshotEquipmentSteps(grid, connectDevices)) { }
    }

    private IEnumerable<bool> RestoreSnapshotEquipmentSteps(EntityUid grid, bool connectDevices)
    {
        if (connectDevices)
            foreach (var _ in RemoveRetiredEquipmentSteps(grid)) yield return true;
        var ship = Comp<ParkingShuttleComponent>(grid);
        _salvage.RestoreGridExpeditions(grid, ship.ExpeditionsEnabled,
            ship.ExpeditionsEnabled.HasValue ? ship.ExpeditionCooldown : null,
            ship.ExpeditionsEnabled.HasValue ? ship.ExpeditionNextOffer : null);
        var objects = new List<EntityUid>();
        var placement = EntityManager.System<ConsolePlacementSystem>();
        var conflicts = new List<EntityUid>();
        foreach (var entity in Descendants(grid))
        {
            objects.Add(entity);
            // Staging stays paused until publication. Evaluate a complete stack before removing any member.
            if (connectDevices && TryComp<ConsolePlacementComponent>(entity, out var console) &&
                console.Kind == ConsolePlacementKind.Tabletop &&
                Transform(entity) is { Anchored: true } transform && transform.ParentUid == grid &&
                !placement.CanPlace(transform.Coordinates, console.Kind, entity))
                conflicts.Add(entity);
            yield return true;
        }
        // Old snapshots could contain an active shield without its runtime references.
        RemComp<ShipShieldedComponent>(grid);
        foreach (var entity in objects)
        {
            yield return true;
            if (HasComp<ShipShieldComponent>(entity))
            {
                if (TryComp<ParkingOriginalComponent>(entity, out var original))
                    ship.OriginalItems.Remove(original.Identity);
                Del(entity);
                continue;
            }

            if (Transform(entity).Anchored &&
                TryComp<HardpointAnchorableOnlyComponent>(entity, out var weapon) && weapon.anchoredTo == null)
                _hardpoints.TryAnchorToHardpoint(entity, weapon);

            _upgradePower.RestoreUpgradeBases(entity);
            _construction.RestoreMachineParts(entity);

            // These legacy fields contain absolute times from the source session.
            // Post-mapinit snapshots skip the magnets' MapInit timer reset.
            if (TryComp<MaterialStorageMagnetPickupComponent>(entity, out var storageMagnet))
                storageMagnet.NextScan = _timing.CurTime;
            if (TryComp<MaterialReclaimerMagnetPickupComponent>(entity, out var reclaimerMagnet))
                reclaimerMagnet.NextScan = _timing.CurTime;
            if (TryComp<MagnetPickupComponent>(entity, out var pickupMagnet))
                pickupMagnet.NextScan = _timing.CurTime;

            if (TryComp<GunComponent>(entity, out var gun))
                EntityManager.System<SharedGunSystem>().RefreshModifiers((entity, gun));
            if (TryComp<MaterialReclaimerComponent>(entity, out var reclaimer))
                EntityManager.System<MaterialReclaimerSystem>().RestoreAfterLoad(entity, reclaimer);
            if (TryComp<AmeControllerComponent>(entity, out var ame))
                EntityManager.System<AmeControllerSystem>().RestoreAfterLoad(entity, ame);
            if (TryComp<ArtifactAnalyzerComponent>(entity, out var analyzer))
                EntityManager.System<ArtifactAnalyzerSystem>().RestoreAfterLoad(entity, analyzer);

            if (TryComp<FuelGeneratorComponent>(entity, out var generator))
                _generators.SetFuelGeneratorOn(entity, generator.On, generator);

            if (connectDevices && TryComp<DeviceNetworkComponent>(entity, out var device))
                _deviceNetwork.RestoreDeviceConnection(entity, device);
        }

        if (ship.ResearchConnections is { } connections)
        {
            foreach (var (client, server) in connections)
            {
                if (server is { } target && _transform.GetGrid(client) == grid && _transform.GetGrid(target) == grid)
                    _research.RegisterClient(client, target);
                yield return true;
            }
            ship.ResearchConnections = null;
        }
        else
        {
            // Legacy snapshots did not store the selected server. Only reconnect when the choice is unambiguous.
            var servers = objects.Where(HasComp<ResearchServerComponent>).Take(2).ToArray();
            if (servers.Length == 1)
                foreach (var client in objects.Where(HasComp<ResearchClientComponent>))
                {
                    _research.RegisterClient(client, servers[0]);
                    yield return true;
                }
        }

        foreach (var entity in objects)
        {
            yield return true;
            if (TerminatingOrDeleted(entity))
                continue;
            if (HasComp<MaterialStorageComponent>(entity))
            {
                _appearance.SetData(entity, MaterialStorageVisuals.Inserting, HasComp<InsertingMaterialStorageComponent>(entity));
            }
            if (TryComp<LatheComponent>(entity, out var lathe))
                EntityManager.System<LatheSystem>().RestoreAfterLoad(entity, lathe);
        }
        foreach (var entity in conflicts)
        {
            if (TryComp<ParkingOriginalComponent>(entity, out var original))
                ship.OriginalItems.Remove(original.Identity);
            Del(entity);
            yield return true;
        }
        if (HasComp<Content.Server._Mono.FireControl.FireControlGridComponent>(grid))
            EntityManager.System<FireControlSystem>().RefreshControllables(grid);
    }
    private bool HasExcludedParent(EntityUid entity, HashSet<EntityUid> excluded, EntityUid grid)
    {
        for (var parent = Transform(entity).ParentUid; parent.IsValid() && parent != grid; parent = Transform(parent).ParentUid)
            if (excluded.Contains(parent)) return true;
        return false;
    }

    private HashSet<EntityUid> ConfiscatedEntities(EntityUid grid, IEnumerable<EntityUid> excluded)
    {
        var prohibited = excluded.Where(entity => Prohibited(entity, grid)).ToHashSet();
        var procurement = EntityManager.System<Content.Server._DeepLagoon.Procurement.ProcurementSystem>();
        return excluded.Where(entity => !procurement.ProtectsCrypto(entity) &&
            (prohibited.Contains(entity) || HasExcludedParent(entity, prohibited, grid))).ToHashSet();
    }
    private void DetachOriginalSurvivors(EntityUid grid, HashSet<EntityUid> excluded)
    {
        foreach (var entity in Descendants(grid).ToArray())
        {
            if (!IsOriginal(entity, grid) || !HasExcludedParent(entity, excluded, grid)) continue;
            var position = Vector2.Transform(_transform.GetWorldPosition(entity), _transform.GetInvWorldMatrix(grid));
            var rotation = _transform.GetWorldRotation(entity) - _transform.GetWorldRotation(grid);
            _containers.TryRemoveFromContainer(entity);
            _transform.SetCoordinates(entity, new EntityCoordinates(grid, position));
            _transform.SetLocalRotation(entity, rotation);
        }
    }

    private void ReportOriginalEquipmentMismatch(EntityUid source, EntityUid restored)
    {
        var expected = Descendants(source, IsParkingAudio)
            .Where(entity => IsSnapshotEntity(entity) && IsOriginal(entity, source))
            .ToDictionary(entity => Comp<ParkingOriginalComponent>(entity).Identity);
        var actual = Descendants(restored)
            .Where(entity => IsOriginal(entity, restored))
            .Select(entity => Comp<ParkingOriginalComponent>(entity).Identity)
            .ToHashSet();
        if (actual.SetEquals(expected.Keys))
            return;

        var missing = expected.Where(pair => !actual.Contains(pair.Key)).Select(pair => pair.Value).ToArray();
        var examples = string.Join(", ", missing.Take(12).Select(entity => ToPrettyString(entity).ToString()));
        var unexpected = actual.Count - (expected.Count - missing.Length);
        Log.Warning($"Не всё штатное оборудование прошло проверку загрузки. " +
            $"Грид {ToPrettyString(source)}. Исходных: {expected.Count}, восстановлено: {actual.Count}, " +
            $"пропало: {missing.Length}, лишних: {unexpected}. Пропавшее оборудование: {examples}");
    }

    private Dictionary<EntityUid, EntityUid> MatchSnapshotEntities(SnapshotWrite snapshot, EntityUid restored,
        Dictionary<EntityUid, EntityUid>? origins = null, Reconstruction.ItemManifest? manifest = null)
    {
        var matches = new Dictionary<EntityUid, EntityUid>();
        foreach (var entity in Descendants(restored))
        {
            if (TryComp<YamlUidComponent>(entity, out var id) && snapshot.Written.TryGetValue(id.Uid, out var original))
            {
                matches.Add(entity, original);
                // Map the final YAML id through the filtered clone to the original live item.
                if (manifest != null && origins != null && origins.TryGetValue(original, out var live))
                    _items.Remember(manifest, id.Uid, live);
            }
        }
        return matches;
    }

    private EntityUid[] ReportSnapshotOmissions(EntityUid source, SnapshotWrite snapshot, Dictionary<EntityUid, EntityUid> matches)
    {
        var loaded = matches.Values.ToHashSet();
        var missing = snapshot.Omitted.Concat(snapshot.Written.Values.Where(entity => !loaded.Contains(entity))).ToArray();
        if (missing.Length != 0)
        {
            var examples = string.Join(", ", missing.Take(12).Select(entity => ToPrettyString(entity).ToString()));
            Log.Warning($"Снимок шаттла {ToPrettyString(source)} восстановлен без {missing.Length} объектов: {examples}");
        }
        return missing;
    }

    public string FilteredSnapshot(EntityUid grid, bool preserveUpgrades = false)
        => FilteredSnapshotSteps(grid, false, preserveUpgrades).Last()!.Data;

    private string FilteredSnapshot(EntityUid grid, out HashSet<EntityUid> omitted, out HashSet<EntityUid> retained)
    {
        var result = FilteredSnapshotSteps(grid, false).Last()!;
        omitted = result.Omitted;
        retained = result.Retained;
        return result.Data;
    }

    private sealed record FilteredSnapshotResult(string Data, HashSet<EntityUid> Omitted, HashSet<EntityUid> Retained,
        Reconstruction.ItemManifest? Manifest = null, SnapshotWrite? Full = null);

    private IEnumerable<FilteredSnapshotResult?> FilteredSnapshotSteps(EntityUid grid, bool backgroundEncode, bool preserveUpgrades = false)
        => PrepareStorageSnapshots(grid, backgroundEncode, preserveUpgrades, keepFull: false);

    private IEnumerable<FilteredSnapshotResult?> PrepareStorageSnapshots(EntityUid grid, bool backgroundEncode,
        bool preserveUpgrades, bool keepFull)
    {
        SnapshotWrite initial = default!;
        foreach (var step in WriteSnapshotSteps(grid, recover: !keepFull, backgroundEncode, idleParking: false, includeRuntime: keepFull))
        {
            if (step == null) yield return null;
            else initial = step;
        }
        _savePhase = "load_clone";
        EntityUid clone = default;
        foreach (var loaded in LoadSnapshotCloneSteps(initial.Data, backgroundEncode))
            if (loaded is { } entity) clone = entity;
            else yield return null;
        try
        {
            yield return null;
            _savePhase = "filter_clone";
            var origins = MatchSnapshotEntities(initial, clone);
            var omitted = ReportSnapshotOmissions(grid, initial, origins).ToHashSet();
            if (keepFull && omitted.Count != 0)
                throw new InvalidDataException("Проверка полного снимка выявила потерю предметов. Шаттл остался на парковке.");
            var excluded = ExcludedEntities(clone).ToHashSet();
            DetachOriginalSurvivors(clone, excluded);
            foreach (var entity in excluded.Where(e => !HasExcludedParent(e, excluded, clone)).ToArray()) Del(entity);
            ClearSoldStorageResources(clone);
            if (!preserveUpgrades) NormalizeStoredEquipment(clone, origins);
            Comp<ParkingShuttleComponent>(clone).Parked = false;
            for (var attempt = 0; attempt < MaximumSnapshotAttempts; attempt++)
            {
                yield return null;
                SnapshotWrite snapshot = default!;
                foreach (var step in SerializeSnapshotSteps(clone, true, backgroundEncode))
                {
                    if (step == null) yield return null;
                    else snapshot = step;
                }
                // Validation needs only the serialized data and UID mappings.
                // Hand the private filter copy to staged cleanup before allocating
                // the next hull. The parked source stays intact until commit.
                if (backgroundEncode)
                {
                    RetireSnapshotClone(clone);
                    clone = EntityUid.Invalid;
                }
                _savePhase = "validate_load";
                // Validate the actual load path before committing and removing anything from the live ship.
                EntityUid check = default;
                foreach (var loaded in LoadSnapshotCloneSteps(snapshot.Data, backgroundEncode))
                    if (loaded is { } entity) check = entity;
                    else yield return null;
                try
                {
                    yield return null;
                    _savePhase = "validate_snapshot";
                    if (GetCategory(check) != GetCategory(grid))
                        throw new InvalidDataException("Снимок не прошёл проверку категории шаттла.");
                    var unexpected = ExcludedEntities(check);
                    if (unexpected.Count != 0)
                        throw new InvalidDataException("Снимок содержит недопустимые предметы: " +
                            string.Join(", ", unexpected.Take(8).Select(entity => Prototype(entity)?.ID ?? Name(entity))) + ".");
                    if (!_map.GetAllTiles(grid, Comp<MapGridComponent>(grid)).Select(tile => (tile.GridIndices, tile.Tile)).ToHashSet()
                        .SetEquals(_map.GetAllTiles(check, Comp<MapGridComponent>(check)).Select(tile => (tile.GridIndices, tile.Tile))))
                        throw new InvalidDataException("Геометрия шаттла не прошла проверку загрузки.");
                    if (_docking.GetDocks(grid).Count != 0 && _docking.GetDocks(check).Count == 0)
                        throw new InvalidDataException("После загрузки шаттл потерял все стыковочные порты и его нельзя вернуть с парковки.");

                    var manifest = backgroundEncode && !keepFull ? _items.BeginManifest() : null;
                    var matches = MatchSnapshotEntities(snapshot, check, origins, manifest);
                    var lostDuringLoad = false;
                    foreach (var missing in ReportSnapshotOmissions(grid, snapshot, matches))
                    {
                        if (!origins.TryGetValue(missing, out var original))
                            continue;
                        omitted.Add(original);
                        lostDuringLoad |= !snapshot.Omitted.Contains(missing);
                    }

                    origins = matches.Where(pair => origins.ContainsKey(pair.Value))
                        .ToDictionary(pair => pair.Key, pair => origins[pair.Value]);
                    if (!lostDuringLoad)
                    {
                        var retained = origins.Values.ToHashSet();
                        ReportOriginalEquipmentMismatch(grid, check);
                        yield return new(snapshot.Data, omitted, retained, manifest, keepFull ? initial : null);
                        yield break;
                    }

                    // Re-save the loaded copy so items returned at the console cannot also reappear on redemption.
                    (clone, check) = (check, clone);
                }
                finally { if (check.IsValid()) RetireSnapshotClone(check); }
            }
            throw new InvalidDataException("Проверка снимка не стабилизировалась после четырёх попыток; исходный шаттл сохранён.");
        }
        finally { if (clone.IsValid()) RetireSnapshotClone(clone); }
    }
    private Task<string> Save(Context context, Guid slot, Guid token)
    {
        if (_saveWork != null) throw new InvalidOperationException("Дождитесь завершения текущего сохранения шаттла.");
        var user = context.Session.UserId.UserId;
        if (!_reviews.TryGetValue(user, out var review) || review.Token != token || review.Slot != slot || review.Expires < _timing.RealTime
            || OwnedShip(context) != review.Grid) throw new InvalidOperationException("Сначала запросите проверку сохранения ещё раз.");
        var grid = review.Grid;
        ValidateStorage(context, grid, slot);
        if (ReviewHash(grid) != review.Hash) { _reviews.Remove(user); throw new InvalidOperationException("Состав исключаемых предметов или размер изменился. Проверьте список заново."); }
        // Undock before serialization so joints and docking references to the live station cannot enter the file.
        // A failed save leaves the intact source ship safely parked and freely recallable.
        if (!Comp<ParkingShuttleComponent>(grid).Parked)
            Park(context.Console, grid, context.Character);
        else
        {
            // A ship parked before this release can still have NPCs aboard.
            EvacuateParkingOccupants(grid, NearbyStationDocks(context.Console));
            ReleaseGhosts(Descendants(grid).Where(HasComp<GhostComponent>).ToList());
        }
        var work = new SaveWork(context, slot, grid, PrepareStorageSnapshots(grid, true, preserveUpgrades: true, keepFull: true).GetEnumerator());
        _saveWork = work;
        return work.Completion.Task;
    }

    private SavePlan PrepareSavePlan(SaveWork work, FilteredSnapshotResult snapshot) =>
        PrepareSavePlan(work.Grid, work.Context.Session.UserId.UserId, work.Context.Character, _shift, snapshot);

    private SavePlan PrepareSavePlan(EntityUid grid, Guid owner, int character, Guid shift, FilteredSnapshotResult snapshot)
    {
        var ship = Comp<ParkingShuttleComponent>(grid);
        var retained = snapshot.Retained;
        // Count each removed item once, including nested cargo. A container's own
        // appraisal excludes its children, which can individually survive transfer.
        var confiscated = snapshot.Full is { } full
            ? full.Written.Values.ToHashSet()
            : ConfiscatedEntities(grid, ExcludedEntities(grid));
        confiscated.ExceptWith(retained);
        var researchSale = QuoteResearchSale(retained);
        var materialValue = StoredMaterialValue(retained);
        var confiscatedValue = confiscated.Where(entity => snapshot.Full != null || IsSnapshotEntity(entity))
            .Sum(entity => _pricing.GetPriceWithVendingDiscount(entity, grid, includeContents: false));
        var price = (int) Math.Clamp(confiscatedValue + materialValue + researchSale.Price, 0, int.MaxValue);
        var payout = price > 0 ? new ParkingPayout(Guid.NewGuid(), owner, character, price) : null;
        var stored = new StoredShuttle(ship.Identity, Name(grid), ship.OwnerName, GetCategory(grid), ship.OriginalPrice,
            snapshot.Data, "", SavedShift: shift, PurchasedWithVoucher: ship.PurchasedWithVoucher,
            OriginFaction: ship.OriginFaction, OwnerProfile: ship.ParkingProfile, Vessel: ship.Vessel, UpgradesPreserved: true);
        return new(stored, payout, retained, confiscatedValue, materialValue, researchSale.Price,
            researchSale.Unsupported, snapshot.Full);
    }

    private string FinishSavedShip(SaveWork work, SavePlan plan)
    {
        var context = work.Context;
        var grid = work.Grid;
        var user = context.Session.UserId.UserId;
        var ship = Comp<ParkingShuttleComponent>(grid);
        ForgetFreeParkingAfterPaidSave(ship.Identity);
        RecordPaidSave(plan);
        _items.Stored(ship.Identity, plan.Full!.Manifest, "платная парковка", grid, context.Actor, context.Console);
        RemoveParkedShip(grid, ship);
        _reviews.Remove(user);
        return "Шаттл сохранён. До конца смены его можно вернуть бесплатно со всем содержимым.";
    }

    private void RecordPaidSave(SavePlan plan)
    {
        if (plan.Payout is { } payout)
            EntityManager.System<Content.Server._DeepLagoon.Procurement.ProcurementSystem>()
                .CaptureParkingManifest(payout.Id, payout.Owner, payout.Character, payout.Amount, plan.ConfiscatedValue,
                    plan.MaterialValue, plan.ResearchPrice, plan.UnsupportedResearch, plan.Retained);
        IEnumerable<EntityUid> persisted = plan.Full is { } full ? full.Written.Values : plan.Retained;
        var recovery = EntityManager.System<Content.Server._DeepLagoon.CrashRecovery.CrashRecoverySystem>();
        recovery.ResearchPersisted(persisted);
        recovery.Persisted(persisted);
    }

    private void RemoveParkedShip(EntityUid grid, ParkingShuttleComponent ship)
    {
        var deeds = AllEntityQuery<Content.Shared._NF.Shipyard.Components.ShuttleDeedComponent>();
        var cards = new List<EntityUid>();
        while (deeds.MoveNext(out var entity, out var deed)) if (entity != grid && deed.ShuttleUid == grid) cards.Add(entity);
        foreach (var card in cards) RemComp<Content.Shared._NF.Shipyard.Components.ShuttleDeedComponent>(card);
        // Split-off grids are not part of this single-grid snapshot and must not be deleted with it.
        _shipyard.DetachShuttleFragments(grid);
        Del(grid);
        if (ship.ReturnStation is { } former && Exists(former) && TryComp<Content.Shared.Station.Components.StationDataComponent>(former, out var formerData) && formerData.Grids.Count == 0)
            _stations.DeleteStation(former, formerData);
        if (_parkingMaps.Remove(grid, out var parking) && Exists(parking)) Del(parking);
    }
}
