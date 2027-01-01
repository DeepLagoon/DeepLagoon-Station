using Content.Shared.Botany.Components;
using Robust.Shared.Network;

namespace Content.Shared.Botany.Systems;

/// <summary>Bind per-specimen progress to the authoritative species/round map.</summary>
public sealed partial class PlantSelectorStateSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;

    /// <summary>
    /// For an editable packet, pass its owned snapshot, not the packet or prototype.
    /// The caller obtains both identifiers from the authoritative map and validates
    /// purchased nodes against that map before changing this set.
    /// </summary>
    public PlantSelectorStateComponent BindToMap(EntityUid specimen, string roundSeed, string speciesId)
    {
        if (!_net.IsServer)
            throw new InvalidOperationException("Selector progress is server-owned.");
        if (!HasComp<PlantComponent>(specimen) || string.IsNullOrEmpty(roundSeed) ||
            string.IsNullOrEmpty(speciesId) ||
            MetaData(specimen).EntityPrototype is { } prototype && prototype.ID != speciesId)
            throw new ArgumentException("Expected a plant or its owned snapshot with a valid map identity.");

        var state = EnsureComp<PlantSelectorStateComponent>(specimen);
        if (state.RoundSeed != roundSeed || state.SpeciesId != speciesId)
        {
            state.RoundSeed = roundSeed;
            state.SpeciesId = speciesId;
            state.OwnedNodes = new(StringComparer.Ordinal) { "root" };
            state.HarvestSingleOverride = null;
            state.HarvestModeOverride = null;
        }

        return state;
    }
}
