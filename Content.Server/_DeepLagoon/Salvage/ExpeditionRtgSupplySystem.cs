using System.Linq;
using Content.Server.Salvage.Expeditions;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Construction.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._DeepLagoon.Salvage;

/// <summary>
/// Applies the RTG supply roll once to the generated surface, before its destination is published.
/// Room objects, resolved random markers and filled crates are one batch, so nested containers
/// cannot reroll the chance. Player ships and later built/unpacked machines are never revisited.
/// </summary>
public sealed partial class ExpeditionRtgSupplySystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    private readonly Dictionary<EntProtoId, bool> _rtgPrototypes = new();

    internal static int RetainedCount(int original, double roll)
        => original <= 0 || roll >= .5 ? 0 : Math.Max(1, original / 4);

    private bool IsRtgPrototype(EntProtoId prototype)
    {
        if (_rtgPrototypes.TryGetValue(prototype, out var known)) return known;
        var result = prototype.Id == "GeneratorRTG" || _prototypes.EnumerateParents<EntityPrototype>(prototype)
            .Any(parent => parent.ID == "GeneratorRTG");
        _rtgPrototypes[prototype] = result;
        return result;
    }

    private bool IsRtg(EntityUid uid)
    {
        if (TryComp<FlatpackComponent>(uid, out var flatpack) && flatpack.Entity is { } packed)
            return IsRtgPrototype(packed);
        return Prototype(uid) is { } prototype && IsRtgPrototype(prototype.ID);
    }

    /// <summary>Generation-only; the job yields between bounded traversal/deletion batches.</summary>
    internal IEnumerable<bool> ApplyGeneratedSupply(EntityUid map, Random random)
    {
        if (!HasComp<SalvageExpeditionComponent>(map) || HasComp<ExpeditionRtgSupplyComponent>(map))
            yield break;
        var completed = AddComp<ExpeditionRtgSupplyComponent>(map);
        var pending = new Stack<EntityUid>();
        var candidates = new List<EntityUid>();
        pending.Push(map);
        var batch = 0;
        while (pending.TryPop(out var uid))
        {
            if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid)) continue;
            // A container/flatpack brought from a previously visited expedition is already accepted loot.
            if (TryComp<ExpeditionLootOriginComponent>(uid, out var origin) && origin.Expedition != map) continue;
            // Include native unowned loot grids, but never a registered player's ship or its contents.
            if (uid != map && HasComp<MapGridComponent>(uid) &&
                (TryComp<ShipOwnershipComponent>(uid, out var ownership) && ownership.OwnerUserId.UserId != Guid.Empty ||
                 TryComp<ParkingShuttleComponent>(uid, out var parked) && parked.OwnerAccount != Guid.Empty)) continue;
            if (IsRtg(uid)) candidates.Add(uid);
            var children = Transform(uid).ChildEnumerator;
            while (children.MoveNext(out var child)) pending.Push(child);
            if (++batch % 64 == 0) yield return true;
        }

        completed.OriginalCount = candidates.Count;
        completed.RetainedCount = RetainedCount(candidates.Count, candidates.Count == 0 ? 1 : random.NextDouble());
        // Choose a uniform subset rather than systematically retaining one room/prototype first.
        for (var i = candidates.Count - 1; i > 0; i--)
        {
            var other = random.Next(i + 1);
            (candidates[i], candidates[other]) = (candidates[other], candidates[i]);
        }
        for (var i = completed.RetainedCount; i < candidates.Count; i++)
        {
            if (!TerminatingOrDeleted(candidates[i])) Del(candidates[i]);
            if (++batch % 64 == 0) yield return true;
        }
    }
}

/// <summary>Serialized one-time generation receipt, not a recurring loot or unpacking rule.</summary>
[RegisterComponent]
public sealed partial class ExpeditionRtgSupplyComponent : Component
{
    [DataField] public int OriginalCount;
    [DataField] public int RetainedCount;
}
