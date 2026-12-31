using System;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization.Manager.Attributes;

namespace Content.Server.Botany.Systems;

/// <summary>Server-owned lifecycle state on a living plant, saved with that
/// plant. The shared botany genotype copier excludes SERVER namespaces,
/// even on its cloneLifecycle path, so seeds and species replacements never
/// inherit this counter. Existing pre-feature plants start tracking at zero.</summary>
[RegisterComponent]
public sealed partial class PlantHarvestHistoryComponent : Component
{
    [DataField] public int CompletedHarvests;

    public int? KnownCompleted => CompletedHarvests >= 0 ? CompletedHarvests : null;

    // Saturation is intentional; a damaged negative save is never converted into
    // a known history and an overflowing count can never wrap into a bonus exploit.
    public void RecordCompleted()
    {
        if (CompletedHarvests >= 0 && CompletedHarvests < int.MaxValue)
            CompletedHarvests++;
    }
}
