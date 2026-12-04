using Content.Shared.FixedPoint;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;

namespace Content.Shared.Body.Organ;

public sealed partial class OrganComponent
{
    [DataField("intCap"), AutoNetworkedField]
    public FixedPoint2 IntegrityCap = 120;

    [DataField("integrity"), AutoNetworkedField]
    public FixedPoint2 OrganIntegrity = 120;

    [DataField, AutoNetworkedField]
    public bool Indestructible;

    [DataField, AutoNetworkedField]
    public OrganSeverity OrganSeverity = OrganSeverity.Normal;

    [DataField]
    public SoundSpecifier OrganDestroyedSound =
        new SoundCollectionSpecifier("OrganDestroyed");

    public Dictionary<(string, EntityUid), FixedPoint2>
        IntegrityModifiers = new();

    [DataField]
    public Dictionary<OrganSeverity, FixedPoint2>
        IntegrityThresholds = new()
        {
            { OrganSeverity.Normal, 120 },
            { OrganSeverity.Damaged, 60 },
            { OrganSeverity.Destroyed, 0 },
        };

    public KeyValuePair<OrganSeverity, FixedPoint2>[]?
        SortedIntegrityThresholds;

    [DataField]
    public Dictionary<OrganSeverity, FixedPoint2>
        HealSeverityFloor = new()
        {
            { OrganSeverity.Normal, 0 },
            { OrganSeverity.Damaged, 10 },
            { OrganSeverity.Destroyed, 30 },
        };
}
