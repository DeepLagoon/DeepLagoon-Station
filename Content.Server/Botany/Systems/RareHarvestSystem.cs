using Content.Server.Nutrition.EntitySystems;
using Content.Server.Spawners;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany.Systems;

[RegisterComponent]
public sealed partial class RareHarvestReserveComponent : Component
{
    [DataField] public string Reagent = "";
    [DataField] public int Cents;
}

public sealed partial class RareHarvestSystem : EntitySystem
{
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private FoodFreshnessSystem _freshness = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SolutionContainerManagerComponent, ProduceGrownEvent>(OnGrown);
        SubscribeLocalEvent<ProduceComponent, EntityProductSpawnedEvent>(OnProduceProductSpawned);
        SubscribeLocalEvent<RareHarvestReserveComponent, EntityProductSpawnedEvent>(OnReservedProductSpawned);
    }

    private void OnGrown(Entity<SolutionContainerManagerComponent> product, ref ProduceGrownEvent args)
    {
        var proto = MetaData(product).EntityPrototype?.ID;
        const string id = "DLFangsap";
        if (proto != "MobTomatoKiller" || HasComp<RareHarvestReserveComponent>(product))
            return;

        if (!TryComp<ProduceComponent>(product, out var produce) ||
            produce.PlantProtoId?.Id != "KillerTomatoPlants" ||
            produce.PlantData is not { } snapshot || !HasComp<PlantComponent>(snapshot) ||
            Transform(snapshot).ParentUid != product.Owner)
            return;

        if (!_solutions.TryGetSolution(product.Owner, produce.TargetSolution, out var target, out var solution))
            return;

        // ProduceGrownEvent follows the native/selector fill at the frozen crop potency.
        // Move only what was actually produced. A cut and a destruction share this reserve.
        var amount = solution.GetTotalPrototypeQuantity(id);
        if (amount <= FixedPoint2.Zero)
            return;
        var reserve = EnsureComp<RareHarvestReserveComponent>(product);
        reserve.Reagent = id;
        reserve.Cents = solution.RemoveReagent(id, amount).Value;
        _solutions.UpdateChemicals(target.Value);
    }

    private void OnProduceProductSpawned(Entity<ProduceComponent> source, ref EntityProductSpawnedEvent args)
    {
        MeatSpawned(source.Owner, args.Product);
    }

    private void OnReservedProductSpawned(Entity<RareHarvestReserveComponent> source, ref EntityProductSpawnedEvent args)
    {
        // Preserve the reserve independently of produce data (e.g. an old
        // saved entity), but never process a spawn twice when both are present.
        if (!HasComp<ProduceComponent>(source.Owner))
            MeatSpawned(source.Owner, args.Product);
    }

    // The first actual piece with room takes the whole reserve.
    private void MeatSpawned(EntityUid source, EntityUid meat)
    {
        if (MetaData(source).EntityPrototype?.ID != "MobTomatoKiller" ||
            MetaData(meat).EntityPrototype?.ID != "FoodMeatTomato")
            return;

        // Both actual meat spawn paths raise this event for every piece. A
        // real harvested mob keeps its own frozen genetics until it is spent.
        // Ordinary NPCs and their drops remain untouched. Every grown piece
        // gets a timer, including the ones that did not receive the Fang reserve.
        if (TryComp<ProduceComponent>(source, out var produce) &&
            produce.PlantProtoId?.Id == "KillerTomatoPlants" &&
            produce.PlantData is { } snapshot && HasComp<PlantComponent>(snapshot) &&
            Transform(snapshot).ParentUid == source)
            _freshness.StartRawHarvestFood(meat);

        // Independently preserve the existing one-time payment of the reserve.
        if (TryComp<RareHarvestReserveComponent>(source, out var reserve) && reserve.Cents > 0)
            Deposit(meat, reserve);
    }

    private void Deposit(EntityUid item, RareHarvestReserveComponent reserve)
    {
        if (!_solutions.TryGetSolution(item, "food", out var target, out var solution))
            return;

        if (TryTransferReserve(reserve, solution))
            _solutions.UpdateChemicals(target.Value);
    }

    internal static bool TryTransferReserve(RareHarvestReserveComponent reserve, Solution solution)
    {
        var amount = FixedPoint2.FromCents(reserve.Cents);
        if (reserve.Reagent != "DLFangsap" || amount <= 0 || (long)solution.Volume.Value + amount.Value > int.MaxValue)
            return false;

        solution.MaxVolume = FixedPoint2.Max(solution.MaxVolume, solution.Volume + amount);
        solution.AddReagent(reserve.Reagent, amount);
        reserve.Cents = 0;
        return true;
    }
}
