using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.EntityEffects;
using Content.Shared.EntityEffects.Effects.Botany.PlantAttributes;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server.EntityEffects.Effects.Botany.PlantAttributes;

/// <summary>Apply only to live genes through the same stat adjustment systems used by native botany.</summary>
public sealed partial class PlantMutateOrdinaryStatEntityEffectSystem : EntityEffectSystem<PlantComponent, PlantMutateOrdinaryStat>
{
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private PlantHolderSystem _holder = default!;
    [Dependency] private PlantSystem _plant = default!;

    protected override void Effect(Entity<PlantComponent> entity, ref EntityEffectEvent<PlantMutateOrdinaryStat> args)
    {
        if (_holder.IsDead(entity.Owner) || MetaData(entity.Owner).EntityPrototype is not { } species)
            return;
        var prototype = new EntProtoId(species.ID);
        var stat = args.Effect.Stat;
        var step = args.Effect.Step;
        var roll = _random.NextFloat();
        var rounding = _random.NextFloat();
        float Delta(float current, float innate) =>
            PlantOrdinaryStatMutationRules.Delta(stat, current, innate, step, roll, rounding);

        if (!_botany.TryGetPlantComponent<PlantComponent>(null, prototype, out var innate))
            return;
        switch (stat)
        {
            case OrdinaryPlantStat.Endurance: _plant.AdjustEndurance(entity.AsNullable(), (int)Delta(entity.Comp.Endurance, innate.Endurance)); break;
            case OrdinaryPlantStat.Yield: _plant.AdjustYield(entity.AsNullable(), (int)Delta(entity.Comp.Yield, innate.Yield)); break;
            case OrdinaryPlantStat.Lifespan: _plant.AdjustLifespan(entity.AsNullable(), (int)Delta(entity.Comp.Lifespan, innate.Lifespan)); break;
            case OrdinaryPlantStat.Maturation: _plant.AdjustMaturation(entity.AsNullable(), Delta(entity.Comp.Maturation, innate.Maturation)); break;
            case OrdinaryPlantStat.Production: _plant.AdjustProduction(entity.AsNullable(), Delta(entity.Comp.Production, innate.Production)); break;
            case OrdinaryPlantStat.Potency: _plant.AdjustPotency(entity.AsNullable(), Delta(entity.Comp.Potency, innate.Potency)); break;
        }
    }
}
