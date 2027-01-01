using System;
using Content.Server.Botany.Systems;
using Content.Server.Kitchen.Components;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.Nutrition.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Kitchen;
using Content.Shared.Nutrition;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class FoodFreshnessConsumerTests
{
    // Native grinder start computes EndTime from WorkTime. A test-only zero-work
    // subtype allows start, expiry and finish in the same tick without illegal writes
    // to the active component or waiting for the unrelated expiry sweeper.
    [TestPrototypes]
    private const string ZeroWorkGrinder = @"
- type: entity
  id: FreshnessConsumerImmediateGrinder
  parent: KitchenReagentGrinder
  components:
  - type: ReagentGrinder
    workTime: 0
";

    [Test]
    public async Task ActualExpiredFruitRejectsEatingStartCompletionAndSeedExtractionBeforeSweep()
    {
        await using var pair=await PoolManager.GetServerClient();
        var map=await pair.CreateTestMap();
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            var timing=pair.Server.ResolveDependency<IGameTiming>();
            var user=e.SpawnEntity("MobHuman",map.GridCoords);
            var fruit=e.SpawnEntity("FoodTomato",map.GridCoords);
            var food=e.GetComponent<FoodComponent>(fruit);
            var solutions=e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(fruit,food.Solution,out _,out var sol),Is.True);
            var original=sol!.Volume;
            var timer=e.GetComponent<FoodFreshnessTimerComponent>(fruit);
            timer.LastSample-=TimeSpan.FromMinutes(121);
            var feed=e.System<FoodSystem>().TryFeed(user,user,fruit,food);
            Assert.That(feed.Success,Is.False);
            Assert.That(feed.Handled,Is.True);
            Assert.That(sol.Volume,Is.EqualTo(original));

            // A completed do-after can arrive after a valid eating start but before the
            // once-per-second expiry conversion. It must not split any actual reagents.
            var completed=new ConsumeDoAfterEvent(food.Solution,"");
            completed.DoAfter=new Content.Shared.DoAfter.DoAfter(1,new DoAfterArgs(e,user,1f,completed,
                eventTarget:fruit,target:user,used:fruit),timing.CurTime);
            e.EventBus.RaiseLocalEvent(fruit,completed);
            Assert.That(completed.Handled,Is.True);
            Assert.That(sol.Volume,Is.EqualTo(original));

            var extractor=e.SpawnEntity("SeedExtractor",map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(extractor).Powered=true;
            var before=e.EntityQueryEnumerator<SeedComponent>();
            var count=0;while(before.MoveNext(out _,out _))count++;
            var extract=new InteractUsingEvent(user,fruit,extractor,map.GridCoords);
            e.EventBus.RaiseLocalEvent(extractor,extract);
            Assert.That(extract.Handled,Is.True);
            Assert.That(e.IsQueuedForDeletion(fruit),Is.False,"The guard only rejects; expiry conversion owns deletion.");
            var after=e.EntityQueryEnumerator<SeedComponent>();
            var afterCount=0;while(after.MoveNext(out _,out _))afterCount++;
            Assert.That(afterCount,Is.EqualTo(count));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ActualGrinderFinishingMixedBatchSkipsExpiredFruitAndProcessesFreshFruit()
    {
        await using var pair=await PoolManager.GetServerClient();
        var map=await pair.CreateTestMap();
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            var timing=pair.Server.ResolveDependency<IGameTiming>();
            var grinder=e.SpawnEntity("FreshnessConsumerImmediateGrinder",map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(grinder).Powered=true;
            var slots=e.System<ItemSlotsSystem>();
            var beaker=slots.GetItemOrNull(grinder,SharedReagentGrinder.BeakerSlotId);
            if(beaker is null)
            {
                beaker=e.SpawnEntity("Beaker",map.GridCoords);
                Assert.That(slots.TryInsert(grinder,SharedReagentGrinder.BeakerSlotId,beaker.Value,null),Is.True);
            }
            var containers=e.System<SharedContainerSystem>();
            var chamber=containers.EnsureContainer<Container>(grinder,SharedReagentGrinder.InputContainerId);
            var expired=e.SpawnEntity("FoodTomato",map.GridCoords);
            var fresh=e.SpawnEntity("FoodTomato",map.GridCoords);
            Assert.That(containers.Insert(expired,chamber),Is.True);
            Assert.That(containers.Insert(fresh,chamber),Is.True);
            var start=new ReagentGrinderStartMessage(GrinderProgram.Juice);
            e.EventBus.RaiseLocalEvent(grinder,start);
            Assert.That(e.TryGetComponent<ActiveReagentGrinderComponent>(grinder,out var active),Is.True);
            Assert.That(active!.EndTime,Is.EqualTo(timing.CurTime),"Native start must schedule completion this tick.");
            e.GetComponent<FoodFreshnessTimerComponent>(expired).LastSample-=TimeSpan.FromMinutes(121);
            e.System<ReagentGrinderSystem>().Update(0);
            Assert.That(e.IsQueuedForDeletion(expired),Is.False,"Expiry conversion owns deletion of expired food.");
            Assert.That(e.IsQueuedForDeletion(fresh),Is.True,"Fresh fruit should be processed normally.");
            Assert.That(e.System<SharedSolutionContainerSystem>().TryGetFitsInDispenser(beaker.Value,out _,out var solution),Is.True);
            Assert.That(solution!.Volume.Float(),Is.EqualTo(10f));
        });
        await pair.CleanReturnAsync();
    }
}
