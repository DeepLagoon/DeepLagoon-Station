using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server.Chat.Systems;
using Content.Server.Shuttles.Components;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Chat;
using Content.Shared.Prototypes;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

/// <summary>
/// Periodic point-defense scan. Warns shuttles entering the base bubble and
/// fires a warning shot from a temporary turret gun after the grace period.
/// </summary>
public sealed class BaseAntiAirSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IPrototypeManager _proto = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly GunSystem _gun = default!;
    [Dependency] private readonly ChatSystem _chat = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<BaseAntiAirComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(EntityUid uid, BaseAntiAirComponent comp, MapInitEvent args)
    {
        comp.NextScanTime = _timing.CurTime + comp.ScanInterval;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;

        var q = EntityQueryEnumerator<BaseAntiAirComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var aa, out var xform))
        {
            if (aa.Disabled || now < aa.NextScanTime)
                continue;

            aa.NextScanTime = now + aa.ScanInterval;
            Dirty(uid, aa);

            if (aa.PowerSource != null && !Exists(aa.PowerSource.Value))
            {
                aa.Disabled = true;
                aa.WarnedTarget = null;
                continue;
            }

            var target = FindShuttle(xform, aa.ScanRadius);
            if (target == null)
            {
                aa.WarnedTarget = null;
                aa.FireAllowedTime = default;
                continue;
            }

            if (aa.WarnedTarget != target)
            {
                aa.WarnedTarget = target;
                aa.FireAllowedTime = now + aa.WarningDelay;
                WarnShuttle(target.Value, xform.MapID);
            }

            if (now < aa.FireAllowedTime)
                continue;

            FireWarningShot(uid, aa, target.Value);
            aa.FireAllowedTime = now + aa.ScanInterval * 2f;
        }
    }

    private EntityUid? FindShuttle(TransformComponent origin, float radius)
    {
        var originPos = _transform.GetWorldPosition(origin);
        EntityUid? best = null;
        var bestDist = radius * radius;

        var q = EntityQueryEnumerator<ShuttleComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out var shuttle, out var xform))
        {
            if (!shuttle.Enabled || xform.MapID != origin.MapID)
                continue;
            var dist = (_transform.GetWorldPosition(xform) - originPos).LengthSquared();
            if (dist >= bestDist)
                continue;
            bestDist = dist;
            best = uid;
        }

        return best;
    }

    private void WarnShuttle(EntityUid shuttle, MapId mapId)
    {
        var q = EntityQueryEnumerator<ShuttleConsoleComponent, TransformComponent>();
        while (q.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.MapID != mapId)
                continue;
            _chat.TrySendInGameICMessage(
                uid,
                Loc.GetString("planetary-factions-aa-warning"),
                InGameICChatType.Speak,
                ChatTransmitRange.Normal,
                ignoreActionBlocker: true);
        }
    }

    private void FireWarningShot(EntityUid hq, BaseAntiAirComponent aa, EntityUid shuttle)
    {
        if (!TryComp<TransformComponent>(shuttle, out var targetXform))
            return;
        if (!_proto.HasIndex<EntityPrototype>(aa.TurretGunPrototype))
            return;

        var gunUid = Spawn(aa.TurretGunPrototype, Transform(hq).Coordinates);
        if (!TryComp<GunComponent>(gunUid, out var gun))
        {
            QueueDel(gunUid);
            return;
        }

        _gun.AttemptShoot(hq, gunUid, gun, targetXform.Coordinates);
        QueueDel(gunUid);
    }
}
