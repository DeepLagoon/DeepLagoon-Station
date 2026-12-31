using Content.Shared.Interaction;

namespace Content.Shared.MouseRotator;

/// <summary>
/// This handles rotating an entity based on mouse location
/// </summary>
/// <see cref="MouseRotatorComponent"/>
public abstract partial class SharedMouseRotatorSystem : EntitySystem
{
    [Dependency] private Robust.Shared.Timing.IGameTiming _clock = default!;
    private TimeSpan _nextStaleRotationLog;

    [Dependency] private RotateToFaceSystem _rotate = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeAllEvent<RequestMouseRotatorRotationEvent>(OnRequestRotation);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // TODO maybe `ActiveMouseRotatorComponent` to avoid querying over more entities than we need?
        // (if this is added to players)
        // (but arch makes these fast anyway, so)
        var query = EntityQueryEnumerator<MouseRotatorComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var rotator, out var xform))
        {
            if (rotator.GoalRotation == null)
                continue;

            if (_rotate.TryRotateTo(
                    uid,
                    rotator.GoalRotation.Value,
                    frameTime,
                    rotator.AngleTolerance,
                    MathHelper.DegreesToRadians(rotator.RotationSpeed),
                    xform))
            {
                // Stop rotating if we finished
                rotator.GoalRotation = null;
                Dirty(uid, rotator);
            }
        }
    }

    private void OnRequestRotation(RequestMouseRotatorRotationEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } ent
            || !TryComp<MouseRotatorComponent>(ent, out var rotator))
        {
            // Input in flight and local prediction replays can outlive combat mode or a body switch.
            // Never grant rotation to an entity that no longer has the component.
            if (_clock.IsFirstTimePredicted && _clock.RealTime >= _nextStaleRotationLog)
            {
                _nextStaleRotationLog = _clock.RealTime + TimeSpan.FromSeconds(30);
                Log.Debug("Ignored obsolete rotation input without an attached mouse rotator.");
            }
            return;
        }

        rotator.GoalRotation = msg.Rotation;
        Dirty(ent, rotator);
    }
}
