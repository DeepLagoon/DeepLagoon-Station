using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Server._DeepLagoon.GuardTurret;

[RegisterComponent]
public sealed partial class GuardTurretComponent : Component
{
    [DataField] public float Range = 10;
    [DataField] public bool Infinite;
    [DataField] public float StunCost = 200;
    [DataField] public EntProtoId StunBolt = "BulletDLGuardTaser";
    [DataField] public EntProtoId ApCartridge = "Cartridge762x51mmPlasteelAP";
    [DataField] public EntProtoId ApBullet = "Bullet762x51mmPlasteelAP";
    [DataField] public SoundSpecifier StunSound = new SoundPathSpecifier("/Audio/Weapons/Guns/Gunshots/taser.ogg");
    [DataField] public SoundSpecifier ApSound = new SoundPathSpecifier("/Audio/Weapons/Guns/Gunshots/gun_sentry.ogg");

    // Persist the character identity, never an entity reference to an off-grid installer.
    [DataField] public Guid OwnerUser;
    [DataField] public int OwnerProfile;
    public EntityUid? Installer;

    // World references are rebuilt on placement. An incident lasts only until that target is stopped.
    public readonly HashSet<EntityUid> Doors = new();
    public readonly Dictionary<EntityUid, GuardResponse> Targets = new();
    public EntityUid? FiringAt;
    public bool FiringAp;
}

public enum GuardResponse : byte
{
    Intrusion,
    DefensiveStun,
    DefensiveAp
}

[RegisterComponent]
public sealed partial class PackedGuardTurretComponent : Component
{
    [DataField(required: true)] public EntProtoId Turret;
}
