using System;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Nutrition.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Input;
using Content.Shared.Nutrition.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Kitchen;

[TestFixture]
public sealed class FoodAssemblyChaosTests : InteractionTest
{
    // All actions after the fixture are native client inputs. Randomly choose
    // existing objects, wrong targets, duplicate interactions and drop/re-pickup.
    // In particular, adding to an already finished burger must conserve food.
    [TestCase(101)]
    [TestCase(9187)]
    public async Task ChaoticFoodAssemblyConservesEveryReagent(int seed)
    {
        var random = new Random(seed);
        foreach (var id in Enumerable.Repeat("FoodBreadBunBottom", 4)
                     .Concat(Enumerable.Repeat("FoodBreadBunTop", 4))
                     .Concat(Enumerable.Repeat("FoodTomato", 10))
                     .Concat(Enumerable.Repeat("FoodPotato", 6)))
            await SpawnTarget(id);

        Solution ReadAllFood()
        {
            var totals = new Solution();
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            foreach (var (food, transform) in SEntMan.EntityQuery<FoodComponent, TransformComponent>())
            {
                if (transform.MapID != MapId || SEntMan.IsQueuedForDeletion(food.Owner))
                    continue;
                if (!solutions.TryGetSolution(food.Owner, food.Solution, out _, out var solution))
                    continue;
                Assert.That(solution!.Volume, Is.LessThanOrEqualTo(solution.MaxVolume), $"capacity at {food.Owner}");
                foreach (var (id, amount) in solution.Contents)
                    totals.AddReagent(id, amount);
            }
            return totals;
        }

        Solution expected = default!;
        await Server.WaitAssertion(() => expected = ReadAllFood());
        Assert.That(expected.Volume.Value, Is.Positive);
        var added = 0;
        var dropped = 0;
        var clicks = 0;
        for (var step = 0; step < 100; step++)
        {
            NetEntity candidate = default;
            NetCoordinates coords = default;
            bool drop = false;
            int beforeLayers = 0;
            string action = "";
            await Server.WaitAssertion(() =>
            {
                var held = Hands.ActiveHandEntity;
                var food = SEntMan.EntityQuery<FoodComponent, TransformComponent>()
                    .Where(x => x.Item2.MapID == MapId && x.Item1.Owner != held && !SEntMan.IsQueuedForDeletion(x.Item1.Owner))
                    .Select(x => x.Item1.Owner).OrderBy(x => SEntMan.GetNetEntity(x)).ToArray();
                Assert.That(food, Is.Not.Empty);
                beforeLayers = SEntMan.EntityQuery<FoodSequenceStartPointComponent, TransformComponent>()
                    .Where(x => x.Item2.MapID == MapId).Sum(x => x.Item1.FoodLayers.Count);
                if (held.HasValue && random.Next(5) == 0)
                {
                    drop = true;
                    candidate = SEntMan.GetNetEntity(food[0]);
                    action = $"drop held {held}";
                    return;
                }
                var bottoms = food.Where(x => SEntMan.HasComponent<FoodSequenceStartPointComponent>(x)).ToArray();
                var pool = held.HasValue && bottoms.Length > 0 && random.Next(4) != 0 ? bottoms : food;
                var selected = pool[random.Next(pool.Length)];
                candidate = SEntMan.GetNetEntity(selected);
                coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(selected).Coordinates);
                action = $"use {held?.ToString() ?? "empty hand"} -> {SEntMan.GetComponent<MetaDataComponent>(selected).EntityPrototype?.ID}({candidate})";
            });
            TestContext.Progress.WriteLine($"food chaos seed={seed} step={step}: {action}");
            Target = candidate;
            if (drop)
            {
                await PressKey(ContentKeyFunctions.Drop);
                dropped++;
            }
            else
            {
                await PressKey(EngineKeyFunctions.Use, coordinates: coords, cursorEntity: candidate);
                clicks++;
            }
            await RunTicks(5);
            await Server.WaitAssertion(() =>
            {
                var actual = ReadAllFood();
                Assert.That(actual.Volume, Is.EqualTo(expected.Volume), $"seed={seed} step={step} {action}");
                Assert.That(actual.Contents.Count, Is.EqualTo(expected.Contents.Count), $"seed={seed} step={step} new/lost reagent kind");
                foreach (var (id, amount) in expected.Contents)
                    Assert.That(actual.GetReagentQuantity(id), Is.EqualTo(amount), $"seed={seed} step={step} {action}: {id}");
                var afterLayers = SEntMan.EntityQuery<FoodSequenceStartPointComponent, TransformComponent>()
                    .Where(x => x.Item2.MapID == MapId).Sum(x => x.Item1.FoodLayers.Count);
                added += Math.Max(0, afterLayers - beforeLayers);
            });
        }
        Assert.That(added, Is.GreaterThanOrEqualTo(2), "random walk did not actually assemble meals");
        Assert.That(dropped, Is.Positive, "random walk did not drop anything");
        TestContext.Progress.WriteLine($"food chaos seed={seed}: clicks={clicks} drops={dropped} accepted layers={added}, all reagents conserved");
    }
}
