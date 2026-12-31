using Robust.Shared.GameStates;
using Robust.Shared.Analyzers;
namespace Content.Shared.Botany.Components;

/// <summary>Transient server-derived operational growth read model. Not a gene or saved snapshot component.</summary>
[RegisterComponent,NetworkedComponent,AutoGenerateComponentState(raiseAfterAutoHandleState:true)]
public sealed partial class PlantSelectorGrowthProjectionComponent : Component
{
    [AutoNetworkedField] public bool Active;
    [AutoNetworkedField] public int Yield;
    [AutoNetworkedField] public float Maturation;
    [AutoNetworkedField] public float Production;
    [AutoNetworkedField] public float? Lifespan;
    [AutoNetworkedField] public HarvestType? HarvestMode;
    [AutoNetworkedField] public float? WaterConsumption;
    [AutoNetworkedField] public float? NutrientConsumption;
    [AutoNetworkedField] public float? ToxinsTolerance;
    [AutoNetworkedField] public float? RecoveryMultiplier;
    [AutoNetworkedField] public float? TemperatureRangeBonusK;
    [AutoNetworkedField] public bool SleepWithoutWater;
}
