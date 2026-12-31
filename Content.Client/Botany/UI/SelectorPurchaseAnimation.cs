using System;
using System.Collections.Generic;

namespace Content.Client.Botany.UI;

/// <summary>One clipped draw segment; true only after ownership was authoritatively observed.</summary>
public readonly record struct SelectorPurchaseStroke(string From, string To, float Start, float End, float Alpha, bool Confirmed);

/// <summary>Presentation-only request pulse and short confirmed acquisition wave. Never changes the plan or ownership.</summary>
public sealed class SelectorPurchaseAnimation
{
    private const float PendingPeriod = .8f;
    private const float PendingTail = .22f;
    private const float PendingLimit = 5.5f;
    private const float SuccessFill = .36f;
    private const float SuccessDuration = .48f;
    private enum Phase : byte { Idle, Pending, Confirmed }
    private Phase _phase;
    private float _elapsed;
    private readonly List<SelectorMapEdge> _segments = new();
    private readonly HashSet<string> _initialOwned = new(StringComparer.Ordinal);
    private readonly HashSet<string> _targets = new(StringComparer.Ordinal);

    public int SegmentCount => _segments.Count;

    /// <summary>Compile one real incoming edge for each ordered purchase step once, outside drawing.
    /// Existing studied anchors are preferred; otherwise select an earlier reachable step deterministically.</summary>
    public bool Begin(IEnumerable<string> mapNodes, IReadOnlyList<SelectorMapEdge> mapEdges,
        IEnumerable<string> ownedBefore, IReadOnlyList<string> orderedPurchase)
    {
        Cancel();
        var valid = new HashSet<string>(mapNodes, StringComparer.Ordinal);
        _initialOwned.UnionWith(ownedBefore);
        if (_initialOwned.Count == 0 || !_initialOwned.IsSubsetOf(valid) || orderedPurchase.Count == 0)
        {
            Cancel();
            return false;
        }
        var reachable = new HashSet<string>(_initialOwned, StringComparer.Ordinal);
        foreach (var target in orderedPurchase)
        {
            if (!valid.Contains(target) || reachable.Contains(target))
            {
                Cancel();
                return false;
            }
            string? anchor = null;
            foreach (var edge in mapEdges)
            {
                var candidate = edge.From == target ? edge.To : edge.To == target ? edge.From : null;
                if (candidate == null || !reachable.Contains(candidate))
                    continue;
                if (anchor == null || Prefer(candidate, anchor))
                    anchor = candidate;
            }
            if (anchor == null)
            {
                Cancel();
                return false;
            }
            _segments.Add(new SelectorMapEdge(anchor, target));
            _targets.Add(target);
            reachable.Add(target);
        }
        _phase = Phase.Pending;
        return true;
    }

    private bool Prefer(string candidate, string current)
    {
        var candidateOwned = _initialOwned.Contains(candidate);
        var currentOwned = _initialOwned.Contains(current);
        return candidateOwned != currentOwned ? candidateOwned : string.CompareOrdinal(candidate, current) < 0;
    }

    /// <summary>No success effect unless all and only the requested nodes are newly owned, and the current
    /// authoritative selection actually contains the entire acquisition and prior owned set.</summary>
    public bool Complete(IEnumerable<string> newlyOwned, IEnumerable<string> currentOwned)
    {
        if (_phase != Phase.Pending || !_targets.SetEquals(newlyOwned))
        {
            Cancel();
            return false;
        }
        var current = new HashSet<string>(currentOwned, StringComparer.Ordinal);
        if (current.Count != _initialOwned.Count + _targets.Count ||
            !_initialOwned.IsSubsetOf(current) || !_targets.IsSubsetOf(current))
        {
            Cancel();
            return false;
        }
        _phase = Phase.Confirmed;
        _elapsed = 0;
        return true;
    }

    /// <summary>A later authoritative reset must not leave the old green overlay on another selection.</summary>
    public void ObserveOwned(IReadOnlySet<string> owned)
    {
        if (_phase == Phase.Confirmed && (!_initialOwned.IsSubsetOf(owned) || !_targets.IsSubsetOf(owned)))
            Cancel();
    }

    public void Cancel()
    {
        _phase = Phase.Idle;
        _elapsed = 0;
        _segments.Clear();
        _initialOwned.Clear();
        _targets.Clear();
    }

    /// <summary>Only a visual clock. No artificial request delay, no layout work and no per-frame allocation.</summary>
    public void Advance(float dt)
    {
        if (_phase == Phase.Idle || !float.IsFinite(dt) || dt <= 0)
            return;
        _elapsed += dt;
        if (_elapsed >= (_phase == Phase.Confirmed ? SuccessDuration : PendingLimit))
            Cancel();
    }

    public bool TrySample(int index, out SelectorPurchaseStroke stroke)
    {
        stroke = default;
        if (_phase == Phase.Idle || index < 0 || index >= _segments.Count)
            return false;
        var segment = _segments[index];
        var count = _segments.Count;
        float start, end, alpha;
        var confirmed = _phase == Phase.Confirmed;
        if (confirmed)
        {
            // Every edge has a slot along the same short total timeline. Even 40
            // acquired nodes finish in .36 s; the accumulated fill fades together.
            start = 0;
            end = Math.Clamp(_elapsed / SuccessFill * count - index, 0, 1);
            alpha = 1 - Math.Clamp((_elapsed - SuccessFill) / (SuccessDuration - SuccessFill), 0, 1);
        }
        else
        {
            // A cyclic travelling pulse, not a purported progress bar. Nothing
            // here can acquire a node or generate the confirmed-green colour.
            var head = _elapsed % PendingPeriod / PendingPeriod * (1 + PendingTail);
            start = Math.Clamp((head - PendingTail) * count - index, 0, 1);
            end = Math.Clamp(head * count - index, 0, 1);
            alpha = .7f;
        }
        if (end <= start || alpha <= 0)
            return false;
        stroke = new(segment.From, segment.To, start, end, alpha, confirmed);
        return true;
    }
}
