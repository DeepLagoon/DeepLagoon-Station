using System.Numerics;
using Content.Shared._DeepLagoon.AI;
using Content.Shared.Ghost;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Materials;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.AI;

/// <summary>
/// Owns faction construction beyond the initial layout: fixed build anchors placed by mappers,
/// reconstruction of destroyed structures, player material donations to a stockpile and the
/// lieutenant's right to found a new outpost in the field. Every structure is tracked so a raid
/// leaves a visible scar that engineers can repair instead of silently deleting the base.
/// </summary>
public sealed partial class FactionConstructionSystem : EntitySystem
{
    private const string DeltaOutpost = "DLWarZoneDeltaOutpost";
    private const string InsurgentOutpost = "DLWarZoneInsurgentHideout";

    [Dependency] private FactionAiConfigSystem _config = default!;
    [Dependency] private FactionCareerSystem _career = default!;
    [Dependency] private FactionConvoySystem _convoys = default!;
    [Dependency] private FactionRoadSystem _road = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    private TimeSpan _nextTick;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        if (now < _nextTick)
            return;

        _nextTick = now + TimeSpan.FromSeconds(2);
        RegisterAnchors();
        TickZones(now);
    }

    private void RegisterAnchors()
    {
        var anchors = EntityQueryEnumerator<FactionBuildAnchorComponent, TransformComponent>();
        while (anchors.MoveNext(out var anchorUid, out var anchor, out var anchorXform))
        {
            if (anchor.Registered || anchorXform.MapID == MapId.Nullspace)
                continue;

            var position = _transform.GetWorldPosition(anchorXform);
            var zones = EntityQueryEnumerator<FactionWarZoneRuntimeComponent, TransformComponent>();
            while (zones.MoveNext(out var zoneUid, out var runtime, out var zoneXform))
            {
                if (zoneXform.MapID != anchorXform.MapID || runtime.Owner == null)
                    continue;

                var distance = Vector2.Distance(_transform.GetWorldPosition(zoneXform), position);
                if (distance > MathF.Max(4f, _config.Config.BuildAnchorRadius))
                    continue;

                anchor.Zone = zoneUid;
                anchor.Registered = true;
                break;
            }
        }
    }

    private void TickZones(TimeSpan now)
    {
        var zones = EntityQueryEnumerator<FactionWarZoneComponent, FactionWarZoneRuntimeComponent,
            TransformComponent>();
        while (zones.MoveNext(out var zoneUid, out _, out var runtime, out _))
        {
            if (runtime.Owner == null)
                continue;

            BuildAnchors(zoneUid, runtime, now);
            RebuildStructures(zoneUid, runtime, now);
        }
    }

    // --- Build anchors ---------------------------------------------------------------------

    private void BuildAnchors(EntityUid zoneUid, FactionWarZoneRuntimeComponent runtime, TimeSpan now)
    {
        if (now < runtime.NextBuildAt && runtime.BuiltProps.Count > 0)
            return;

        var anchors = EntityQueryEnumerator<FactionBuildAnchorComponent, TransformComponent>();
        while (anchors.MoveNext(out var anchorUid, out var anchor, out var anchorXform))
        {
            if (anchor.Zone != zoneUid || anchorXform.MapID != runtime.MapId)
                continue;

            if (IsAnchorBuilt(anchorUid, runtime))
                continue;

            var wood = Math.Max(0, anchor.WoodCost);
            var steel = Math.Max(0, anchor.SteelCost);
            if (GetStock(runtime, "Wood") < wood || GetStock(runtime, "Steel") < steel)
                continue;

            var coordinates = _transform.ToCoordinates(new MapCoordinates(
                _transform.GetWorldPosition(anchorXform), runtime.MapId));
            if (!coordinates.IsValid(EntityManager))
                continue;

            runtime.Stockpile["Wood"] = GetStock(runtime, "Wood") - wood;
            runtime.Stockpile["Steel"] = GetStock(runtime, "Steel") - steel;

            runtime.BuiltProps.RemoveAll(record =>
                record.Anchor == anchorUid &&
                (!record.Entity.Valid || TerminatingOrDeleted(record.Entity)));

            var prop = SpawnAtPosition(anchor.Prop, coordinates);
            if (MathF.Abs(anchor.Rotation) > 0.01f)
                _transform.SetLocalRotation(prop, Angle.FromDegrees(anchor.Rotation));

            if (runtime.Owner is { } owner)
            {
                var owned = EnsureComp<FactionOwnedComponent>(prop);
                owned.Faction = owner;
                owned.Zone = zoneUid;

                // Attach tracking component so we can detect destruction and rebuild later.
                var built = EnsureComp<FactionBuiltPropComponent>(prop);
                built.Zone = zoneUid;
                built.Prototype = anchor.Prop.Id;
                built.Rotation = anchor.Rotation;
                built.WoodCost = wood;
                built.SteelCost = steel;
                built.Rebuild = anchor.Rebuild;
            }

            runtime.BuiltProps.Add(new FactionBuiltPropRecord
            {
                Proto = anchor.Prop,
                Offset = _transform.GetWorldPosition(anchorXform) - runtime.WorldPosition,
                Rotation = anchor.Rotation,
                Entity = prop,
                WoodCost = wood,
                SteelCost = steel,
                FromAnchor = true,
                Anchor = anchorUid,
            });

            FactionPersistenceSystem.AddRecentEvent(runtime,
                $"engineer assembled {anchor.Prop.Id}");
            runtime.NextBuildAt = now + TimeSpan.FromSeconds(2f);
            return;
        }
    }

    private bool IsAnchorBuilt(EntityUid anchorUid, FactionWarZoneRuntimeComponent runtime)
    {
        foreach (var record in runtime.BuiltProps)
        {
            if (record.Anchor != anchorUid)
                continue;

            if (record.Entity.Valid && !TerminatingOrDeleted(record.Entity))
                return true;
        }

        return false;
    }

    // --- Reconstruction --------------------------------------------------------------------

    private void RebuildStructures(EntityUid zoneUid, FactionWarZoneRuntimeComponent runtime, TimeSpan now)
    {
        if (now < runtime.NextRebuildAt)
            return;

        var destroyed = 0;
        var rebuilt = 0;

        foreach (var record in runtime.BuiltProps)
        {
            if (record.FromAnchor)
                continue;

            if (record.Entity.Valid && !TerminatingOrDeleted(record.Entity))
                continue;

            destroyed++;
        }

        if (destroyed == 0)
        {
            runtime.StructuresBreached = false;
            return;
        }

        if (!runtime.StructuresBreached)
        {
            runtime.StructuresBreached = true;
            runtime.GarrisonStrength = Math.Max(1, runtime.GarrisonStrength - 2);
            FactionPersistenceSystem.AddRecentEvent(runtime, "base defences breached");
        }

        foreach (var record in runtime.BuiltProps)
        {
            if (record.FromAnchor)
                continue;

            if (record.Entity.Valid && !TerminatingOrDeleted(record.Entity))
                continue;

            if (GetStock(runtime, "Wood") < record.WoodCost ||
                GetStock(runtime, "Steel") < record.SteelCost)
            {
                FactionPersistenceSystem.AddRecentEvent(runtime,
                    "engineers need materials to repair the base");
                runtime.NextRebuildAt = now + TimeSpan.FromSeconds(20);
                return;
            }

            var coordinates = _transform.ToCoordinates(new MapCoordinates(
                runtime.WorldPosition + record.Offset, runtime.MapId));
            if (!coordinates.IsValid(EntityManager))
                continue;

            runtime.Stockpile["Wood"] = GetStock(runtime, "Wood") - record.WoodCost;
            runtime.Stockpile["Steel"] = GetStock(runtime, "Steel") - record.SteelCost;

            var prop = SpawnAtPosition(record.Proto, coordinates);
            if (record.FromAnchor)
                record.Anchor = default;

            if (MathF.Abs(record.Rotation) > 0.001f)
                _transform.SetLocalRotation(prop, record.Rotation);

            if (runtime.Owner is { } owner)
            {
                var owned = EnsureComp<FactionOwnedComponent>(prop);
                owned.Faction = owner;
                owned.Zone = zoneUid;

                // Attach tracking component so we can detect destruction and rebuild later.
                var built = EnsureComp<FactionBuiltPropComponent>(prop);
                built.Zone = zoneUid;
                built.Prototype = record.Proto.Id;
                built.Offset = record.Offset;
                built.Rotation = record.Rotation;
                built.WoodCost = record.WoodCost;
                built.SteelCost = record.SteelCost;
                built.Rebuild = record.FromAnchor; // Anchors always have rebuild enabled
            }

            record.Entity = prop;
            rebuilt++;
        }

        if (rebuilt > 0)
        {
            FactionPersistenceSystem.AddRecentEvent(runtime,
                $"{rebuilt} structures rebuilt by engineers");
        }

        runtime.NextRebuildAt = now + TimeSpan.FromSeconds(15);
    }

    // --- Player participation --------------------------------------------------------------

    public void AppendVerbs(EntityUid zoneUid, FactionWarZoneComponent zone,
        FactionWarZoneRuntimeComponent runtime, EntityUid user, SortedSet<InteractionVerb> verbs)
    {
        if (runtime.Owner is not { } owner || HasComp<GhostComponent>(user) ||
            !HasComp<ActorComponent>(user))
        {
            return;
        }

        verbs.Add(new InteractionVerb
        {
            Text = Loc.GetString("ai-construction-donate-verb"),
            Act = () => DonateHeldMaterials(zoneUid, runtime, owner, user),
        });

        if (!_career.IsMember(user, owner, out var rank) || rank < FactionRank.Lieutenant)
            return;

        verbs.Add(new InteractionVerb
        {
            Text = Loc.GetString("ai-construction-outpost-verb"),
            Act = () => TryFoundOutpost(zoneUid, zone, runtime, owner, user),
        });

        verbs.Add(new InteractionVerb
        {
            Text = Loc.GetString("ai-construction-convoy-verb"),
            Act = () =>
            {
                if (_convoys.DispatchFrom(zoneUid, force: true) is { } convoy)
                {
                    _popup.PopupEntity(Loc.GetString("ai-construction-convoy-done"), user, user);
                    FactionPersistenceSystem.AddRecentEvent(runtime,
                        $"convoy dispatched on {ToPrettyString(user)}'s order");
                }
                else
                {
                    _popup.PopupEntity(Loc.GetString("ai-construction-convoy-none"), user, user);
                }
            },
        });
    }

    private void DonateHeldMaterials(EntityUid zoneUid, FactionWarZoneRuntimeComponent runtime,
        ProtoId<DLFactionPrototype> owner, EntityUid user)
    {
        var wood = 0;
        var steel = 0;
        var toDelete = new List<EntityUid>();

        foreach (var item in _hands.EnumerateHeld(user))
        {
            if (!TryComp<PhysicalCompositionComponent>(item, out var composition))
                continue;

            var itemWood = composition.MaterialComposition.GetValueOrDefault(new ProtoId<MaterialPrototype>("Wood"));
            var itemSteel = composition.MaterialComposition.GetValueOrDefault(new ProtoId<MaterialPrototype>("Steel"));
            if (itemWood <= 0 && itemSteel <= 0)
                continue;

            wood += itemWood;
            steel += itemSteel;
            toDelete.Add(item);
        }

        if (toDelete.Count == 0)
        {
            _popup.PopupEntity(Loc.GetString("ai-construction-donate-empty"), user, user);
            return;
        }

        foreach (var item in toDelete)
            QueueDel(item);

        runtime.Stockpile["Wood"] = GetStock(runtime, "Wood") + wood;
        runtime.Stockpile["Steel"] = GetStock(runtime, "Steel") + steel;
        FactionPersistenceSystem.AddRecentEvent(runtime,
            $"{ToPrettyString(user)} donated {wood} wood and {steel} steel");

        _popup.PopupEntity(Loc.GetString("ai-construction-donate-done",
            ("wood", wood), ("steel", steel)), user, user);
    }

    private void TryFoundOutpost(EntityUid zoneUid, FactionWarZoneComponent zone,
        FactionWarZoneRuntimeComponent runtime, ProtoId<DLFactionPrototype> owner, EntityUid user)
    {
        var now = _timing.CurTime;
        if (now < runtime.NextOutpostAt)
        {
            _popup.PopupEntity(Loc.GetString("ai-construction-outpost-cooldown",
                ("minutes", (int) Math.Ceiling((runtime.NextOutpostAt - now).TotalMinutes))), user, user);
            return;
        }

        if (!TryComp<TransformComponent>(user, out var userXform))
            return;

        var position = _transform.GetWorldPosition(userXform);
        var marker = owner.Id == "DLFactionInsurgents" ? InsurgentOutpost : DeltaOutpost;

        if (!CanFoundOutpost(position, userXform.MapID, zoneUid, user))
            return;

        var woodCost = Math.Max(0, _config.Config.OutpostFoundingWood);
        var steelCost = Math.Max(0, _config.Config.OutpostFoundingSteel);
        if (GetStock(runtime, "Wood") < woodCost || GetStock(runtime, "Steel") < steelCost)
        {
            _popup.PopupEntity(Loc.GetString("ai-construction-outpost-resources",
                ("wood", woodCost), ("steel", steelCost)), user, user);
            return;
        }

        var coordinates = _transform.ToCoordinates(new MapCoordinates(position, userXform.MapID));
        if (!coordinates.IsValid(EntityManager))
            return;

        var outpost = SpawnAtPosition(marker, coordinates);
        if (!TryComp<FactionWarZoneComponent>(outpost, out var outpostZone) ||
            !TryComp<FactionWarZoneRuntimeComponent>(outpost, out var outpostRuntime))
        {
            QueueDel(outpost);
            _popup.PopupEntity(Loc.GetString("ai-construction-outpost-failed"), user, user);
            return;
        }

        runtime.Stockpile["Wood"] = GetStock(runtime, "Wood") - woodCost;
        runtime.Stockpile["Steel"] = GetStock(runtime, "Steel") - steelCost;

        outpostZone.InitialOwner = owner;
        outpostZone.Name = "ai-zone-field-outpost";
        outpostRuntime.Owner = owner;
        outpostRuntime.PendingGarrison = true;
        outpostRuntime.NextGarrisonSpawn = now + TimeSpan.FromSeconds(5);

        runtime.NextOutpostAt = now + TimeSpan.FromMinutes(10);
        FactionPersistenceSystem.AddRecentEvent(runtime,
            $"outpost founded at {position.X:F0},{position.Y:F0} by {ToPrettyString(user)}");
        FactionPersistenceSystem.AddRecentEvent(outpostRuntime,
            $"founded by {ToPrettyString(user)} from {Loc.GetString(zone.Name)}");

        _popup.PopupEntity(Loc.GetString("ai-construction-outpost-done"), user, user);
        Log.Info($"{ToPrettyString(user)} founded a {owner.Id} outpost at {position}.");
    }

    private bool CanFoundOutpost(Vector2 position, MapId mapId, EntityUid origin, EntityUid user)
    {
        var minimum = MathF.Max(8f, _config.Config.OutpostMinDistance);
        var squared = minimum * minimum;

        var zones = EntityQueryEnumerator<TransformComponent, FactionWarZoneComponent>();
        while (zones.MoveNext(out var zoneUid, out var xform, out _))
        {
            if (zoneUid == origin || xform.MapID != mapId)
                continue;

            if (Vector2.DistanceSquared(_transform.GetWorldPosition(xform), position) < squared)
            {
                _popup.PopupEntity(Loc.GetString("ai-construction-outpost-too-close"), user, user);
                return false;
            }
        }

        return true;
    }

    private static int GetStock(FactionWarZoneRuntimeComponent runtime, string resource)
    {
        return runtime.Stockpile.GetValueOrDefault(resource);
    }
}
