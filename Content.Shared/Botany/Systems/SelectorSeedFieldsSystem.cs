using System;
using Content.Shared.Botany.Items.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Shared.Botany.Systems;

/// <summary>Fields whose reference swap is the logical seed change. Does not include presentation.</summary>
public readonly record struct SelectorSeedFieldState(EntProtoId Species, EntityUid? Genetics, float? HealthOverride)
{
    public static SelectorSeedFieldState Read(SeedComponent seed) => new(seed.PlantProtoId, seed.PlantData, seed.HealthOverride);
}

/// <summary>Exclusive, synchronous no-event CAS. The server transaction owner is responsible for
/// validated target preparation, ownership, payment, post-seal replication and cleanup.</summary>
public sealed partial class SelectorSeedFieldsSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;

    public bool TryCompareExchange(EntityUid packet, SeedComponent expectedComponent,
        SelectorSeedFieldState expected, SelectorSeedFieldState replacement)
    {
        if (!_net.IsServer || TerminatingOrDeleted(packet) || EntityManager.IsQueuedForDeletion(packet) ||
            !TryComp<SeedComponent>(packet, out var current) || !ReferenceEquals(current, expectedComponent))
            return false;
        return CompareFields(current, expected, replacement);
    }

    // No Dirty, metadata changes, entity creation/deletion, or events in the critical section.
    internal static bool CompareFields(SeedComponent seed, SelectorSeedFieldState expected, SelectorSeedFieldState replacement)
    {
        if (SelectorSeedFieldState.Read(seed) != expected)
            return false;
        seed.PlantProtoId = replacement.Species;
        seed.PlantData = replacement.Genetics;
        seed.HealthOverride = replacement.HealthOverride;
        return true;
    }

    /// <summary>Outside the transaction only. Network dirty callbacks may be synchronously reentrant.</summary>
    public void Publish(EntityUid packet, SeedComponent expectedComponent, SelectorSeedFieldState current)
    {
        if (_net.IsServer && !TerminatingOrDeleted(packet) && TryComp<SeedComponent>(packet, out var seed) &&
            ReferenceEquals(seed, expectedComponent) && SelectorSeedFieldState.Read(seed) == current)
            Dirty(packet, seed);
    }
}
