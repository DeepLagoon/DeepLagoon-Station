using Content.Shared.Projectiles;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server._DeepLagoon.Performance;

public sealed partial class AdaptiveLoadSystem
{
    [Dependency] private SharedPhysicsSystem _adaptivePhysics = default!;
    private Func<Entity<PhysicsComponent, TransformComponent>, bool>? _previousDormancy;
    private Func<Entity<PhysicsComponent, TransformComponent>, bool>? _dormancy;
    private int _currentDormantBodyChecks;
    // Published before this tick's physics: expose the completed previous tick,
    // rather than the counter that BeginTick has just reset to zero.
    public int DormantBodyChecks { get; private set; }

    private void PublishPhysicsCounters()
    {
        DormantBodyChecks = _currentDormantBodyChecks;
        _currentDormantBodyChecks = 0;
    }

    private void SetPhysicsDormancy(bool enabled)
    {
        if (enabled)
        {
            _dormancy ??= ShouldSuspendBody;
            if (_adaptivePhysics.DormantBodyPredicate == _dormancy) return;
            _previousDormancy = _adaptivePhysics.DormantBodyPredicate;
            _adaptivePhysics.DormantBodyPredicate = _dormancy;
        }
        else if (_dormancy != null && _adaptivePhysics.DormantBodyPredicate == _dormancy)
        {
            _adaptivePhysics.DormantBodyPredicate = _previousDormancy;
            _previousDormancy = null;
        }
    }

    private bool ShouldSuspendBody(Entity<PhysicsComponent, TransformComponent> body)
    {
        // Never suspend grids, projectiles or a parent containing another entity.
        // The engine additionally rejects all constrained/contacted/driven bodies.
        if (!FreezeInactive || body.Comp2.ChildCount != 0 || HasComp<MapGridComponent>(body)
            || HasComp<ProjectileComponent>(body) || !IsDormant(body)) return false;
        _currentDormantBodyChecks++;
        return _previousDormancy == null || _previousDormancy(body);
    }
}
