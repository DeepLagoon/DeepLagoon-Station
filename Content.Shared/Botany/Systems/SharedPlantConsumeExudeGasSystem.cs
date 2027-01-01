using Content.Shared.Atmos;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using JetBrains.Annotations;
using Robust.Shared.Random;

namespace Content.Shared.Botany.Systems;

/// <summary>
/// Consumes and emits configured gases around plants each growth tick, then merges
/// the adjusted gas mixture back into the environment.
/// </summary>
public abstract partial class SharedPlantConsumeExudeGasSystem : EntitySystem
{
    public static float GetExudedAmount(Gas gas, float amount, float potency, int count) =>
        PlantGasMutationRules.Emit(gas, amount, potency, count);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantConsumeExudeGasComponent, PlantCrossPollinateEvent>(OnCrossPollinate);
    }

    [Dependency] private BotanySystem _botany = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private PlantMutationSystem _mutation = default!;

    private void OnCrossPollinate(Entity<PlantConsumeExudeGasComponent> ent, ref PlantCrossPollinateEvent args)
    {
        if (!_botany.TryGetPlantComponent<PlantConsumeExudeGasComponent>(args.PollenData, args.PollenProtoId, out var pollenData))
            return;

        _mutation.CrossGasses(ent, ref ent.Comp.ConsumeGasses, pollenData.ConsumeGasses);
        _mutation.CrossGasses(ent, ref ent.Comp.ExudeGasses, pollenData.ExudeGasses);
        Dirty(ent);
    }

    /// <summary>
    /// Adds a random amount of a random gas to the exude gasses.
    /// </summary>
    [PublicAPI]
    public void MutateRandomExudeGasses(Entity<PlantConsumeExudeGasComponent?> ent, float amount)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        if (PlantGasMutationRules.Mutate(ent.Comp.ExudeGasses, true, amount,
            _random.Prob(.5f), _random.Prob(.5f), _random.Next))
            Dirty(ent);
    }

    /// <summary>
    /// Adds a random amount of a random gas to the consume gasses.
    /// </summary>
    [PublicAPI]
    public void MutateRandomConsumeGasses(Entity<PlantConsumeExudeGasComponent?> ent, float amount)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return;

        if (PlantGasMutationRules.Mutate(ent.Comp.ConsumeGasses, false, amount,
            _random.Prob(.5f), _random.Prob(.5f), _random.Next))
            Dirty(ent);
    }
}
