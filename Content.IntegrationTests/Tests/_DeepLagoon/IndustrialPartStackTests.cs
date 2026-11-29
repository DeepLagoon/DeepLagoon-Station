using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.Economy;
using Content.Server.Cargo.Systems;
using Content.Server.Construction;
using Content.Server.Construction.Components;
using Content.Server.Lathe;
using Content.Server.Power.Components;
using Content.Server.Stack;
using Content.Server.Storage.Components;
using Content.Shared.Cargo.Prototypes;
using Content.Shared.Cargo.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry;
using Content.Shared.Construction.Components;
using Content.Shared.Interaction;
using Content.Shared.Lathe;
using Content.Shared.Materials;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Nutrition.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Prototypes;
using Content.Shared.Research.Prototypes;
using Content.Shared.Research.Components;
using Content.Shared.Stacks;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class IndustrialPartStackTests
{
    [Test]
    public async Task CatalogSplitsAndPricesEveryIndustrialPartByUnit()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var stack = e.System<StackSystem>();
            var pricing = e.System<PricingSystem>();
            var catalog = pair.Server.ProtoMan.EnumeratePrototypes<Robust.Shared.Prototypes.EntityPrototype>()
                .Where(p => !p.Abstract && p.HasComponent<IndustrialPartStackComponent>()).ToArray();
            Assert.That(catalog, Has.Length.EqualTo(40));
            foreach (var prototype in catalog)
            {
                var item = e.SpawnEntity(prototype.ID, MapCoordinates.Nullspace);
                var unitPrice = pricing.GetPrice(item);
                Assert.That(e.GetComponent<StackComponent>(item).Count, Is.EqualTo(1), prototype.ID);
                Assert.That(stack.GetMaxCount(e.GetComponent<StackComponent>(item)), Is.EqualTo(100), prototype.ID);
                stack.SetCount(item, 40);
                Assert.That(pricing.GetPrice(item), Is.EqualTo(unitPrice * 40).Within(0.001), prototype.ID);
                e.GetComponent<StackPriceComponent>(item).Price *= 0.5;
                unitPrice = pricing.GetPrice(item) / 40;
                var split = stack.Split(item, 7, map.GridCoords);
                Assert.That(split, Is.Not.Null, prototype.ID);
                Assert.That(e.GetComponent<StackComponent>(item).Count, Is.EqualTo(33), prototype.ID);
                Assert.That(e.GetComponent<MetaDataComponent>(split!.Value).EntityPrototype!.ID, Is.EqualTo(prototype.ID));
                Assert.That(pricing.GetPrice(split.Value), Is.EqualTo(unitPrice * 7).Within(0.001), prototype.ID);
                Assert.That(stack.TryAdd(split.Value, item), Is.True, prototype.ID);
                Assert.That(e.GetComponent<StackComponent>(item).Count, Is.EqualTo(40), prototype.ID);
                Assert.That(e.IsQueuedForDeletion(split.Value), Is.True, prototype.ID);
                // A zero product modifier also zeros the inherited StaticPrice fallback.
                e.GetComponent<StackPriceComponent>(item).Price = 0;
                if (e.TryGetComponent<StaticPriceComponent>(item, out var fallback)) fallback.Price = 0;
                var zeroSplit = stack.Split(item, 1, map.GridCoords)!.Value;
                Assert.That(pricing.GetPrice(zeroSplit), Is.Zero, prototype.ID);
                Assert.That(stack.TryAdd(zeroSplit, item), Is.True, prototype.ID);
            }
            var tier1 = e.SpawnEntity("CapacitorEconomy1", MapCoordinates.Nullspace);
            var tier2 = e.SpawnEntity("CapacitorEconomy2", MapCoordinates.Nullspace);
            stack.SetCount(tier1, 95);
            stack.SetCount(tier2, 10);
            Assert.That(stack.TryAdd(tier2, tier1), Is.False);
            var donor = e.SpawnEntity("CapacitorEconomy1", MapCoordinates.Nullspace);
            stack.SetCount(donor, 10);
            e.GetComponent<StackPriceComponent>(donor).Price *= 0.5;
            Assert.That(stack.TryAdd(donor, tier1), Is.False, "Merging must not raise the value of discounted products.");
            e.GetComponent<StackPriceComponent>(donor).Price *= 2;
            Assert.That(stack.TryAdd(donor, tier1), Is.True);
            Assert.That(e.GetComponent<StackComponent>(tier1).Count, Is.EqualTo(100));
            Assert.That(e.GetComponent<StackComponent>(donor).Count, Is.EqualTo(5));
            e.GetComponent<StackPriceComponent>(donor).Price = 0;
            e.GetComponent<StackPriceComponent>(tier1).Price = 0;
            e.GetComponent<StaticPriceComponent>(donor).Price = 0;
            stack.SetCount(tier1, 95);
            Assert.That(stack.TryAdd(donor, tier1), Is.False, "Equal zero StackPrice must not hide unequal fallback prices.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AllIndustrialRecipesConsumeUnitsAndProduceTheDeclaredQuantity()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var lathe = e.System<LatheSystem>();
            var stacks = e.System<StackSystem>();
            var containers = e.System<SharedContainerSystem>();
            var materials = e.System<SharedMaterialStorageSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var tested = new HashSet<string>();
            foreach (var machineId in new[] { "IndustrialPressEconomyElectronics", "IndustrialPressEconomyElectronicsMMC", "IndustrialPressEconomyPlates", "IndustrialPressEconomyPlatesMMC", "IndustrialFurnaceEconomy", "IndustrialFurnaceEconomyCompact", "PrecisionAssemblerEconomy", "PrecisionAssemblerEconomyCompact" })
            {
                var machine = e.SpawnEntity(machineId, map.GridCoords);
                e.RemoveComponent<ApcPowerReceiverComponent>(machine);
                lathe.SetLatheMultipliers(machine, time: 0f);
                var comp = e.GetComponent<LatheComponent>(machine);
                var allRecipes = lathe.GetAvailableRecipes(machine, comp, true);
                e.EnsureComponent<TechnologyDatabaseComponent>(machine);
                foreach (var recipeId in allRecipes)
                    e.System<Content.Shared.Research.Systems.SharedResearchSystem>().AddLatheRecipe(machine, recipeId.Id);
                foreach (var recipeId in allRecipes)
                {
                    var recipe = pair.Server.ProtoMan.Index<LatheRecipePrototype>(recipeId);
                    if (recipe.Result is not { } output ||
                        !pair.Server.ProtoMan.Index(output).HasComponent<IndustrialPartStackComponent>() &&
                        !recipe.Entities.Keys.Any(input => pair.Server.ProtoMan.Index(input).HasComponent<IndustrialPartStackComponent>()))
                        continue;
                    TestContext.Progress.WriteLine($"{machineId}: {recipe.ID}");
                    var ingredients = new List<(EntityUid Entity, int Remaining)>();
                    var storage = e.GetComponent<EntityStorageComponent>(machine).Contents;
                    foreach (var (ingredient, needed) in recipe.Entities)
                    {
                        var item = e.SpawnEntity(ingredient, map.GridCoords);
                        if (!e.HasComponent<StackComponent>(item))
                        {
                            Assert.That(containers.Insert(item, storage), Is.True);
                            for (var i = 1; i < needed; i++)
                                Assert.That(containers.Insert(e.SpawnEntity(ingredient, map.GridCoords), storage), Is.True);
                            continue;
                        }
                        stacks.SetCount(item, needed + 3);
                        Assert.That(containers.Insert(item, storage), Is.True);
                        ingredients.Add((item, 3));
                    }
                    foreach (var (material, amount) in recipe.Materials)
                        Assert.That(materials.TryChangeMaterialAmount(machine, material, amount), Is.True);
                    EntityUid? beaker = null;
                    if (recipe.Reagents.Count > 0)
                    {
                        beaker = e.SpawnEntity("BluespaceBeaker", map.GridCoords);
                        Assert.That(solutions.TryGetSolution(beaker.Value, "beaker", out var solution, out _), Is.True);
                        foreach (var (reagent, amount) in recipe.Reagents)
                            solutions.TryAddReagent(solution!.Value, reagent.Id, amount);
                        Assert.That(containers.Insert(beaker.Value, containers.GetContainer(machine, comp.ReagentOutputSlotId!)), Is.True);
                    }
                    var before = Count(e, output.Id);
                    Assert.That(lathe.CanProduce(machine, recipe), Is.True, recipe.ID);
                    Assert.That(lathe.TryAddToQueue(machine, recipe, 1), Is.True, recipe.ID);
                    Assert.That(lathe.TryStartProducing(machine), Is.True, recipe.ID);
                    Assert.That(Count(e, output.Id) - before, Is.EqualTo(recipe.ResultCount), recipe.ID);
                    foreach (var (item, remaining) in ingredients)
                    {
                        Assert.That(e.GetComponent<StackComponent>(item).Count, Is.EqualTo(remaining), recipe.ID);
                        e.DeleteEntity(item);
                    }
                    if (beaker is { } vessel)
                        e.DeleteEntity(vessel);
                    tested.Add(recipe.ID);
                }
                e.DeleteEntity(machine);
            }
            Assert.That(tested.Count, Is.GreaterThanOrEqualTo(25));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BinContentsAndCargoContractCountsRemainCorrect()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var stacks = e.System<StackSystem>();
            var bin = e.SpawnEntity("MatterBinEconomy2", map.GridCoords);
            stacks.SetCount(bin, 40);
            var open = e.System<OpenableSystem>();
            Assert.That(open.TryOpen(bin), Is.False);
            var single = stacks.Split(bin, 1, map.GridCoords)!.Value;
            Assert.That(open.TryOpen(single), Is.True);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(single, "capsule", out var solution, out _), Is.True);
            solutions.TryAddReagent(solution!.Value, "Water", 10);
            open.TryClose(single);
            Assert.That(e.System<IndustrialPartStackSystem>().CanStack(single), Is.False);
            Assert.That(stacks.Split(single, 1, map.GridCoords), Is.Null);
            Assert.That(stacks.TryAdd(single, bin, 1), Is.False);
            var bounty = pair.Server.ProtoMan.Index<CargoBountyPrototype>("MMCBountyT2IndustrialParts");
            var items = new HashSet<EntityUid>();
            foreach (var (id, count) in new[] { ("ComponentBrickEconomy2", 10), ("MicroprocessorEconomy2", 20), ("ElectromagnetEconomy2", 8), ("OpticsEconomy2", 4), ("RadioEconomy2", 4) })
            {
                var item = e.SpawnEntity(id, map.GridCoords);
                stacks.SetCount(item, count);
                items.Add(item);
            }
            Assert.That(e.System<CargoSystem>().IsBountyComplete(new HashSet<EntityUid>(items), bounty.Entries, out var accepted), Is.True);
            Assert.That(accepted, Has.Count.EqualTo(5));
            var brick = items.Single(item => e.GetComponent<MetaDataComponent>(item).EntityPrototype!.ID == "ComponentBrickEconomy2");
            stacks.SetCount(brick, 9);
            Assert.That(e.System<CargoSystem>().IsBountyComplete(items, bounty.Entries, out _), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FramesRestorationAndCuttingPreserveStackQuantities()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var stacks = e.System<StackSystem>();
            var containers = e.System<SharedContainerSystem>();
            var frame = e.SpawnEntity("MachineFrame", map.GridCoords);
            var fc = e.GetComponent<MachineFrameComponent>(frame);
            var circuit = e.SpawnEntity("AutolatheMachineCircuitboard", map.GridCoords);
            var board = e.GetComponent<MachineBoardComponent>(circuit);
            board.Requirements.Clear();
            board.StackRequirements.Clear();
            board.ComponentRequirements.Clear();
            board.TagRequirements.Clear();
            board.Requirements["Capacitor"] = 3;
            board.TagRequirements["MatterBinEconomy1"] = new GenericPartInfo { Amount = 2, DefaultPrototype = "MatterBinEconomy1" };
            Assert.That(containers.Insert(circuit, fc.BoardContainer), Is.True);
            e.System<MachineFrameSystem>().RegenerateProgress(fc);
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var capacitor = e.SpawnEntity("CapacitorEconomy2", map.GridCoords);
            stacks.SetCount(capacitor, 10);
            e.EventBus.RaiseLocalEvent(frame, new InteractUsingEvent(user, capacitor, frame, map.GridCoords));
            Assert.That(e.GetComponent<StackComponent>(capacitor).Count, Is.EqualTo(7));
            Assert.That(fc.Progress["Capacitor"], Is.EqualTo(3));
            var bins = e.SpawnEntity("MatterBinEconomy1", map.GridCoords);
            stacks.SetCount(bins, 40);
            e.EventBus.RaiseLocalEvent(frame, new InteractUsingEvent(user, bins, frame, map.GridCoords));
            Assert.That(e.GetComponent<StackComponent>(bins).Count, Is.EqualTo(39));
            e.System<MachineFrameSystem>().RegenerateProgress(fc);
            Assert.That(fc.TagProgress["MatterBinEconomy1"], Is.EqualTo(1));

            // Restoring a completed machine must count installed stacks in all requirement kinds.
            var machine = e.SpawnEntity("Autolathe", map.GridCoords.Offset(Vector2.UnitY));
            var mc = e.GetComponent<MachineComponent>(machine);
            foreach (var item in mc.PartContainer.ContainedEntities.ToArray()) e.DeleteEntity(item);
            foreach (var item in mc.BoardContainer.ContainedEntities.ToArray()) e.DeleteEntity(item);
            Assert.That(containers.Insert(circuit, mc.BoardContainer), Is.True);
            foreach (var item in fc.PartContainer.ContainedEntities.ToArray())
                Assert.That(containers.Insert(item, mc.PartContainer), Is.True);
            var installedBin = mc.PartContainer.ContainedEntities.Single(item => e.GetComponent<MetaDataComponent>(item).EntityPrototype!.ID == "MatterBinEconomy1");
            stacks.SetCount(installedBin, 2);
            var restore = typeof(ConstructionSystem).GetMethod("RestoreMachineParts", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var original = mc.PartContainer.ContainedEntities.ToArray();
            restore.Invoke(e.System<ConstructionSystem>(), new object[] { machine });
            restore.Invoke(e.System<ConstructionSystem>(), new object[] { machine });
            Assert.That(mc.PartContainer.ContainedEntities, Is.EquivalentTo(original));

            var plate = e.SpawnEntity("ArmorPlateEconomy3", map.GridCoords);
            stacks.SetCount(plate, 10);
            e.GetComponent<ButcherableComponent>(plate).ButcherDelay = 0;
            var knife = e.SpawnEntity("SurvivalKnife", map.GridCoords);
            Assert.That(e.System<SharedHandsSystem>().TryPickupAnyHand(user, knife), Is.True);
            var before = Count(e, "ArmorPlateEconomy3Fragment");
            var cut = new AfterInteractEvent(user, knife, plate, map.GridCoords, canReach: true);
            e.EventBus.RaiseLocalEvent(knife, cut);
            Assert.That(cut.Handled, Is.True);
            Assert.That(e.GetComponent<StackComponent>(plate).Count, Is.EqualTo(9));
            Assert.That(Count(e, "ArmorPlateEconomy3Fragment") - before, Is.EqualTo(4));
        });
        await pair.CleanReturnAsync();
    }

    private static int Count(IEntityManager e, string prototype) => e.EntityQuery<MetaDataComponent>()
        .Where(meta => meta.EntityPrototype?.ID == prototype && !e.IsQueuedForDeletion(meta.Owner))
        .Sum(meta => e.TryGetComponent<StackComponent>(meta.Owner, out var stack) ? stack.Count : 1);
}

