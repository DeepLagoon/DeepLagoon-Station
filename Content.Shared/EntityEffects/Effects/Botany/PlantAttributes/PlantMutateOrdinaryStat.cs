using Content.Shared.Botany.Systems;

namespace Content.Shared.EntityEffects.Effects.Botany.PlantAttributes;

/// <summary>Opt-in ordinary mutagen roll. Other PlantChangeStat users retain their old behavior.</summary>
public sealed partial class PlantMutateOrdinaryStat : EntityEffectBase<PlantMutateOrdinaryStat>
{
    [DataField(required: true)] public OrdinaryPlantStat Stat;
    [DataField(required: true)] public float Step;
}
