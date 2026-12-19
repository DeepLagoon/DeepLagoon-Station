using System.Numerics;
using Content.Shared._Goobstation.Wizard.Projectiles;
using Content.Shared.Mech.Components;
using Robust.Shared.Timing;

namespace Content.Server.Mech.Systems;

[RegisterComponent]
public sealed partial class GygaxDashTrailComponent : Component
{
    public TrailComponent? Trail;
    public TimeSpan StartedAt;
    public TimeSpan EmissionTime;
    public TimeSpan NextTintAt;
}

/// <summary>Uses the same world-space sprite echoes as Sandevistan, with no implant gameplay effects.</summary>
public sealed class GygaxDashTrailSystem : EntitySystem
{
    private static readonly TimeSpan TrailTail = TimeSpan.FromSeconds(0.06);
    private static readonly TimeSpan TintInterval = TimeSpan.FromSeconds(0.05);
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<GygaxDashComponent, GygaxDashStartedEvent>(OnDashStarted);
    }

    private void OnDashStarted(EntityUid uid, GygaxDashComponent dash, ref GygaxDashStartedEvent args)
    {
        // Do not replace a trail owned by a different system.
        if (HasComp<TrailComponent>(uid))
            return;

        var active = EnsureComp<GygaxDashTrailComponent>(uid);
        var trail = AddComp<TrailComponent>(uid);
        active.Trail = trail;
        active.StartedAt = _timing.CurTime;
        active.EmissionTime = dash.DashDuration + TrailTail;
        active.NextTintAt = active.StartedAt + TintInterval;

        trail.RenderedEntity = uid;
        trail.Frequency = 0.045f;
        trail.Lifetime = 0.42f;
        trail.LerpTime = 0.045f;
        trail.MaxParticleAmount = 10;
        trail.Color = Tint(0);
        Dirty(uid, trail);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<GygaxDashTrailComponent>();
        while (query.MoveNext(out var uid, out var active))
        {
            if (active.Trail is not { } trail ||
                !TryComp<TrailComponent>(uid, out var current) || !ReferenceEquals(trail, current))
            {
                RemCompDeferred<GygaxDashTrailComponent>(uid);
                continue;
            }

            var elapsed = now - active.StartedAt;
            if (elapsed >= active.EmissionTime ||
                !TryComp<MechComponent>(uid, out var mech) || mech.Broken || mech.PilotSlot.ContainedEntity == null)
            {
                // The native renderer finishes fading existing echoes without making new ones.
                RemCompDeferred<TrailComponent>(uid);
                RemCompDeferred<GygaxDashTrailComponent>(uid);
                continue;
            }

            if (now < active.NextTintAt)
                continue;

            active.NextTintAt = now + TintInterval;
            trail.Color = Tint((float) (elapsed / active.EmissionTime));
            Dirty(uid, trail);
        }
    }

    private static Color Tint(float progress)
    {
        var hue = (0.50f + 0.57f * Math.Clamp(progress, 0f, 1f)) % 1f;
        return Color.FromHsv(new Vector4(hue, 0.88f, 1f, 0.65f));
    }
}
