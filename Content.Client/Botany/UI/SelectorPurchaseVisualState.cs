using System.Collections.Generic;
using System;
using System.Linq;

namespace Content.Client.Botany.UI;

/// <summary>Presentation only: track the exact outstanding purchase and actual learned
/// IDs in authoritative snapshots. Neither sent requests nor confirmation messages award nodes.</summary>
internal sealed class SelectorPurchaseVisualState
{
    private SelectorQuoteRequest? _request;
    private HashSet<string>? _before;

    public void Begin(SelectorQuoteRequest request, IEnumerable<string> owned)
    {
        _request = request;
        _before = new(owned, StringComparer.Ordinal);
    }

    public void Cancel()
    {
        _request = null;
        _before = null;
    }

    // null: still pending/no animation. Empty: cancel. Non-empty: real newly learned IDs.
    public IReadOnlyList<string>? Observe(SelectorWindowSnapshot? state, bool locked)
    {
        if (_request is not { } request || _before is not { } before)
            return null;

        if (state == null || state.SessionId != request.SessionId ||
            state.SampleId != request.SampleId || state.Map.RoundSeed != request.RoundSeed ||
            state.Map.SpeciesId != request.SpeciesId)
        {
            Cancel();
            return Array.Empty<string>();
        }

        if (state.StateVersion > request.StateVersion && state.Revision != request.Revision)
        {
            // Complete only the exact authoritative acquisition. A species mutation
            // changes map/sample and cancels above; no old-tree success flash.
            var newlyOwned = state.Owned.Where(id => !before.Contains(id)).ToHashSet(StringComparer.Ordinal);
            var expected = request.ExpectedOrderedPath;
            var exact = before.IsSubsetOf(state.Owned) && newlyOwned.SetEquals(expected);
            Cancel();
            return exact ? expected.ToArray() : Array.Empty<string>();
        }

        if (!locked)
        {
            Cancel();
            return Array.Empty<string>();
        }

        return null;
    }
}
