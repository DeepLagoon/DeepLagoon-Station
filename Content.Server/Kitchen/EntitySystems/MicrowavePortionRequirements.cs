using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.Prototypes;

namespace Content.Server.Kitchen.EntitySystems;

/// <summary>Read-only per-portion requirement accounting. Observe only live actual
/// storage members and their drainable solution. Never accumulate unbounded stacks
/// or solution quantities; subtract capped remaining needs instead.</summary>
public sealed class MicrowavePortionRequirements
{
    private readonly Dictionary<EntProtoId, int> _solids = [];
    private readonly Dictionary<ProtoId<ReagentPrototype>, FixedPoint2> _reagents = [];
    private readonly bool _valid;

    public MicrowavePortionRequirements(IReadOnlyDictionary<EntProtoId, FixedPoint2> solids,
        IReadOnlyDictionary<ProtoId<ReagentPrototype>, FixedPoint2> reagents)
    {
        _valid = solids.Count + reagents.Count > 0;
        foreach (var (id, count) in solids)
        {
            if (count <= FixedPoint2.Zero)
                _valid = false;
            _solids[id] = RequiredSolidUnits(count);
        }
        foreach (var (id, quantity) in reagents)
        {
            if (quantity <= FixedPoint2.Zero)
                _valid = false;
            _reagents[id] = quantity;
        }
    }

    // Existing SubtractContents loops i < FixedPoint2 recipe count, i.e. ceilings.
    public static int RequiredSolidUnits(FixedPoint2 count) =>
        count <= FixedPoint2.Zero ? 0 : (int)(((long)count.Value + 99L) / 100L);

    public bool Complete => _valid && _solids.Values.All(x => x == 0) &&
        _reagents.Values.All(x => x == FixedPoint2.Zero);

    public void ObserveSolid(EntProtoId id, int count)
    {
        if (count > 0 && _solids.TryGetValue(id, out var missing))
            _solids[id] = missing - Math.Min(missing, count);
    }

    public void ObserveReagent(ReagentQuantity entry)
    {
        var prototype = entry.Reagent.Prototype;
        if (entry.Quantity > FixedPoint2.Zero && _reagents.TryGetValue(prototype, out var missing))
            _reagents[prototype] = missing - FixedPoint2.Min(missing, entry.Quantity);
    }
}
