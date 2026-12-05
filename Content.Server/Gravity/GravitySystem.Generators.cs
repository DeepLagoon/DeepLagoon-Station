namespace Content.Server.Gravity;

public sealed partial class GravitySystem
{
    private readonly Dictionary<EntityUid, EntityUid> _generatorParents = new();
    private readonly Dictionary<EntityUid, HashSet<EntityUid>> _activeGenerators = new();
    private bool _generatorIndexInitialized;

    private bool HasActiveGenerator(EntityUid parent)
        => _activeGenerators.TryGetValue(parent, out var generators) && generators.Count != 0;

    private void EnsureGeneratorIndex()
    {
        if (_generatorIndexInitialized) return;
        _generatorIndexInitialized = true;
        foreach (var (generator, transform) in EntityQuery<GravityGeneratorComponent, TransformComponent>(true))
            TrackGenerator(generator.Owner, transform.ParentUid, generator.GravityActive);
    }

    private EntityUid? ForgetGenerator(EntityUid generator)
    {
        if (!_generatorParents.Remove(generator, out var parent)) return null;
        if (_activeGenerators.TryGetValue(parent, out var generators))
        {
            generators.Remove(generator);
            if (generators.Count == 0) _activeGenerators.Remove(parent);
        }
        return parent;
    }

    private void TrackGenerator(EntityUid generator, EntityUid parent, bool active)
    {
        if (_generatorParents.TryGetValue(generator, out var previous) && previous == parent && active) return;
        ForgetGenerator(generator);
        if (!active) return;
        _generatorParents.Add(generator, parent);
        if (!_activeGenerators.TryGetValue(parent, out var generators))
            _activeGenerators.Add(parent, generators = new());
        generators.Add(generator);
    }

    private void ClearActiveGrid(EntityUid grid)
    {
        if (!_activeGenerators.Remove(grid, out var generators)) return;
        foreach (var generator in generators) _generatorParents.Remove(generator);
    }

    private void RefreshIndexedGravity(EntityUid parent)
    {
        if (GravityQuery.TryComp(parent, out var gravity) && !gravity.Inherent)
            ApplyGravity(parent, gravity, HasActiveGenerator(parent));
    }

    internal void GeneratorChanged(EntityUid generator, EntityUid parent, bool active)
    {
        EnsureGeneratorIndex();
        var previous = _generatorParents.GetValueOrDefault(generator);
        TrackGenerator(generator, parent, active);
        if (previous.IsValid() && previous != parent) RefreshIndexedGravity(previous);
        RefreshIndexedGravity(parent);
    }

    internal void GeneratorMoved(EntityUid generator, EntityUid parent, EntityUid? oldParent)
    {
        EnsureGeneratorIndex();
        TrackGenerator(generator, parent, true);
        // Preserve the existing parent-change contract: refresh the old parent.
        // The new parent is refreshed on activation or an explicit RefreshGravity.
        if (oldParent is { } old) RefreshIndexedGravity(old);
    }

    internal void GeneratorRemoved(EntityUid generator, EntityUid parent)
    {
        EnsureGeneratorIndex();
        var previous = ForgetGenerator(generator);
        RefreshIndexedGravity(previous ?? parent);
    }
}
