using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Physics;
using Content.Shared.Power;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;

namespace Content.Server._DeepLagoon.GuardTurret;

public sealed partial class GuardTurretSystem
{
    [Dependency] private BatterySystem _batteries = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private RotateToFaceSystem _rotate = default!;
    [Dependency] private SharedGunSystem _guns = default!;

    private const string Magazine = "gun_magazine";
    private const CollisionGroup Blockers =
        CollisionGroup.Impassable | CollisionGroup.InteractImpassable | CollisionGroup.BulletImpassable;

    private void InitializeGun()
    {
        SubscribeLocalEvent<GuardTurretComponent, PowerChangedEvent>(OnPower);
        SubscribeLocalEvent<GuardTurretComponent, ItemSlotInsertAttemptEvent>(OnInsert);
        SubscribeLocalEvent<GuardTurretComponent, TakeAmmoEvent>(OnTakeAmmo);
        SubscribeLocalEvent<GuardTurretComponent, ExaminedEvent>(OnExamine);
    }

    private void OnPower(Entity<GuardTurretComponent> ent, ref PowerChangedEvent args) => SetCharger(ent);

    private void SetCharger(EntityUid uid)
    {
        if (TryComp<BatterySelfRechargerComponent>(uid, out var charger))
            charger.AutoRecharge = Transform(uid).Anchored &&
                TryComp<ApcPowerReceiverComponent>(uid, out var receiver) && receiver.Powered;
    }

    private int StunShots(Entity<GuardTurretComponent> ent)
    {
        var charge = new GetChargeEvent();
        RaiseLocalEvent(ent, ref charge);
        return (int) (charge.CurrentCharge / ent.Comp.StunCost);
    }

    private void OnExamine(Entity<GuardTurretComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || ent.Comp.Infinite)
            return;

        var ammo = new GetAmmoCountEvent();
        if (_slots.GetItemOrNull(ent, Magazine) is { } magazine)
            RaiseLocalEvent(magazine, ref ammo);
        args.PushText(Loc.GetString("dl-guard-turret-ammo", ("rounds", ammo.Count), ("charges", StunShots(ent))));
    }

    private void OnInsert(Entity<GuardTurretComponent> ent, ref ItemSlotInsertAttemptEvent args)
    {
        if (!NextIsAp(args.Item, ent.Comp))
            args.Cancelled = true;
    }

    // The magazine tag also matches FMJ, and a magazine can be refilled with mixed cartridges.
    private bool NextIsAp(EntityUid magazine, GuardTurretComponent guard)
    {
        var next = new CheckShootPrototypeEvent();
        RaiseLocalEvent(magazine, ref next);
        return next.ShootPrototype?.ID == guard.ApCartridge.Id;
    }

    private bool HasAp(Entity<GuardTurretComponent> ent) =>
        ent.Comp.Infinite || _slots.GetItemOrNull(ent, Magazine) is { } mag && NextIsAp(mag, ent.Comp);

    // Only this provider handles TakeAmmoEvent. Never issue rounds to a manual extraction request.
    private void OnTakeAmmo(Entity<GuardTurretComponent> ent, ref TakeAmmoEvent args)
    {
        var guard = ent.Comp;
        if (!args.WillBeFired || args.Shots < 1 || args.User != ent.Owner || guard.FiringAt == null)
            return;

        if (guard.FiringAp && !guard.Infinite)
        {
            if (_slots.GetItemOrNull(ent, Magazine) is { } mag && NextIsAp(mag, guard))
                RaiseLocalEvent(mag, new TakeAmmoEvent(1, args.Ammo, args.Coordinates, ent, true));
            return;
        }

        if (!guard.Infinite && !_batteries.TryUseCharge(ent, guard.StunCost))
            return;

        var bolt = SpawnAttachedTo(guard.FiringAp ? guard.ApBullet : guard.StunBolt, args.Coordinates);
        args.Ammo.Add((bolt, _guns.EnsureShootable(bolt)));
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<GuardTurretComponent, GunComponent>();
        while (query.MoveNext(out var uid, out var guard, out var gun))
        {
            if (guard.Targets.Count == 0 || !Transform(uid).Anchored || !_guns.CanShoot(gun))
                continue;

            Engage((uid, guard), gun, frameTime);
        }
    }

    private void Engage(Entity<GuardTurretComponent> ent, GunComponent gun, float frameTime)
    {
        var guard = ent.Comp;
        EntityUid? selected = null;
        var mode = GuardResponse.Intrusion;
        foreach (var (target, response) in guard.Targets)
        {
            if (!ValidTarget(ent, target) ||
                response != GuardResponse.DefensiveAp && Immobilized(target))
            {
                guard.Targets.Remove(target);
                continue;
            }

            if (selected != null && response <= mode ||
                !_interaction.InRangeUnobstructed(ent.Owner, target, guard.Range, Blockers))
                continue;

            selected = target;
            mode = response;
        }

        if (selected is not { } victim)
            return;

        if (mode == GuardResponse.DefensiveAp && !HasAp(ent))
        {
            mode = GuardResponse.DefensiveStun;
            SetResponse(ent, victim, mode);
        }

        var ap = mode == GuardResponse.DefensiveAp;
        if (!ap && Immobilized(victim))
        {
            guard.Targets.Remove(victim);
            return;
        }

        if (!ap && !guard.Infinite && StunShots(ent) == 0)
            return;

        var delta = _transform.GetWorldPosition(victim) - _transform.GetWorldPosition(ent);
        if (!_rotate.TryRotateTo(ent, delta.ToWorldAngle(), frameTime, Angle.FromDegrees(5), Math.PI / 2))
            return;

        var sound = ap ? guard.ApSound : guard.StunSound;
        if (gun.SoundGunshot != sound)
        {
            _guns.SetSoundGunshot(gun, sound);
            _guns.SetFireRate(gun, ap ? 4.5f : 2f);
            _guns.RefreshModifiers((ent.Owner, gun));
        }

        guard.FiringAt = victim;
        guard.FiringAp = ap;
        try
        {
            _guns.AttemptShoot(ent, ent, gun, Transform(victim).Coordinates, victim);
        }
        finally
        {
            guard.FiringAt = null;
        }
    }

    private bool Immobilized(EntityUid target) =>
        HasComp<StunnedComponent>(target) || HasComp<KnockedDownComponent>(target);
}
