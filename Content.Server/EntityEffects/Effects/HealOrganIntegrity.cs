using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared.Body.Systems;
using Content.Shared.EntityEffects;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Prototypes;

namespace Content.Server.EntityEffects.Effects;

public sealed partial class HealOrganIntegrity : EntityEffect
{
    [DataField(required: true)] public string Slot = string.Empty;
    [DataField(required: true)] public float PerUnit;

    protected override string? ReagentEffectGuidebookText(IPrototypeManager prototype, IEntitySystemManager entSys)
        => Loc.GetString("dl-reagent-heal-organ-integrity");

    public override void Effect(EntityEffectBaseArgs args)
    {
        if (args is not EntityEffectReagentArgs { Quantity: var quantity } || quantity <= 0)
            return;

        var entities = args.EntityManager;
        var target = args.TargetEntity;
        if (entities.System<MobStateSystem>().IsDead(target))
            return;

        var body = entities.System<SharedBodySystem>();
        var trauma = entities.System<TraumaSystem>();
        var healing = quantity * PerUnit;
        foreach (var (id, organ) in body.GetBodyOrgans(target))
        {
            if (organ.Body == target && (organ.SlotId == Slot || Slot == "eyes" && organ.SlotId == "eye"))
                trauma.HealOrganicOrganDamage(id, organ, healing);
        }
    }
}
