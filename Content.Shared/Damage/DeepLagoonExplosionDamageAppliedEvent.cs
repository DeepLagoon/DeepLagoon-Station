using Content.Shared._Shitmed.Targeting;

namespace Content.Shared.Damage;

/// <summary>
/// Raised on the server after a body's explosion or penetrating projectile damage and synchronous damage events have completed.
/// The damage is read-only by convention; it is the actually applied delta.
/// </summary>
[ByRefEvent]
public readonly record struct DeepLagoonExplosionDamageAppliedEvent(DamageSpecifier Damage, bool IsProjectile = false,
    TargetBodyPart? TargetPart = null, IReadOnlyDictionary<EntityUid, DamageSpecifier>? PartDamage = null);
