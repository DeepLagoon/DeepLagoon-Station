#nullable enable annotations

using System;
using System.Linq;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorRipenessTests
{
    [Test]
    public async Task ExactlyThreeScheduledReadyCyclesFreezeOneBatchAndResetAfterCompletion()
    {
        await using var pair=await PoolManager.GetServerClient();
        var testMap=await pair.CreateTestMap();
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            var maps=e.System<PlantSelectorMapSystem>();
            var botany=e.System<BotanySystem>();
            GenomeMap? foundMap=null;GenomeNode? foundNode=null;
            foreach(var species in new[] {
                "TomatoPlants","PotatoPlants","WheatPlants","BananaPlants","CarrotPlants",
                "OrangePlants","ApplePlants","CornPlants","AmbrosiaVulgarisPlants","CherryPlants" })
            {
                if(!maps.TryGetMap(species,out var actual)) continue;
                if(!botany.TryGetPlantComponent<PlantHarvestComponent>(null,new EntProtoId(species),out var nativeHarvest) ||
                    nativeHarvest.HarvestRepeat==HarvestType.SelfHarvest) continue;
                var node=actual.Nodes.FirstOrDefault(n=>n.PropertyId=="ripe");
                if(node is null) continue;
                foundMap=actual;foundNode=node;break;
            }
            var selected=foundMap??throw new InvalidOperationException("No ripe node on test species maps.");
            var nodeId=(foundNode??throw new InvalidOperationException("No ripe node.")).Id;
            var tray=e.SpawnEntity("hydroponicsTray",testMap.GridCoords);
            var plant=e.SpawnEntity(selected.SpeciesId,testMap.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray,plant);
            var holder=e.GetComponent<PlantHolderComponent>(plant);
            var genes=e.GetComponent<PlantComponent>(plant);
            var plants=e.System<PlantSystem>();
            var harvest=e.System<PlantHarvestSystem>();
            plants.AdjustYield(plant,10-genes.Yield);
            plants.AdjustMaturation(plant,1-genes.Maturation);
            plants.AdjustProduction(plant,1-genes.Production);
            plants.AdjustLifespan(plant,(int)(1000-genes.Lifespan));
            e.GetComponent<PlantDataComponent>(plant).ProductPrototypes=["FoodTomato"];
            var nativeRepeat=e.GetComponent<PlantHarvestComponent>(plant);
            if(nativeRepeat.HarvestRepeat==HarvestType.NoRepeat)
                harvest.ChangeHarvestRepeat(plant);
            Assert.That(genes.Yield,Is.EqualTo(10));
            Assert.That(genes.Maturation,Is.EqualTo(1));
            Assert.That(genes.Production,Is.EqualTo(1));
            Assert.That(genes.Lifespan,Is.EqualTo(1000));
            Assert.That(nativeRepeat.HarvestRepeat,Is.EqualTo(HarvestType.Repeat));
            holder.Age=10;holder.LastHarvest=0;holder.ReadyForHarvest=false;holder.YieldMod=1;
            var state=e.EnsureComponent<PlantSelectorStateComponent>(plant);
            state.RoundSeed=selected.RoundSeed;state.SpeciesId=selected.SpeciesId;
            state.OwnedNodes.Add(nodeId);
            var timing=pair.Server.ResolveDependency<IGameTiming>();
            var ripening=e.System<PlantSelectorRipeningSystem>();
            void Scheduled()
            {
                // Set the origin of the native scheduler guard so this test runs a truly
                // due non-forced PlantSystem.UpdatePlant, not a synthetic event.
                holder.LastCycle=timing.CurTime-holder.CycleDelay;
                plants.UpdatePlant(plant);
            }

            Scheduled();
            Assert.That(holder.ReadyForHarvest,Is.True);
            var tracker=e.GetComponent<PlantSelectorRipeningComponent>(plant);
            Assert.That(tracker.CompletedCycles,Is.Zero);
            for(var i=0;i<5;i++) plants.ForceUpdate(plant);
            Assert.That(tracker.CompletedCycles,Is.Zero);
            Scheduled();Scheduled();
            Assert.That(tracker.CompletedCycles,Is.EqualTo(2));
            Assert.That(ripening.GetNewBatchAmount(plant,selected.SpeciesId,10),Is.EqualTo(10));
            Scheduled();
            Assert.That(tracker.CompletedCycles,Is.EqualTo(3));
            Assert.That(ripening.GetNewBatchAmount(plant,selected.SpeciesId,10),Is.EqualTo(13));

            var snapshot=e.System<BotanySystem>().ClonePlantSnapshotData(plant,plant,inheritSelectorState:true);
            Assert.That(snapshot,Is.Not.Null);
            Assert.That(e.HasComponent<PlantSelectorRipeningComponent>(snapshot!.Value),Is.False);

            var config=pair.Server.ResolveDependency<IConfigurationManager>();
            try
            {
                config.SetCVar(HarvestCVars.GridLimit,0);
                harvest.DoHarvest(plant,plant);
                var pending=e.GetComponent<PendingHarvestComponent>(plant);
                Assert.That(pending.Products,Has.Count.EqualTo(13));
                // Remove the node and alter native yield; existing pending products do not change.
                state.OwnedNodes.Remove(nodeId);
                plants.AdjustYield(plant,2-genes.Yield);
                Assert.That(genes.Yield,Is.EqualTo(2));
                Scheduled();
                harvest.DoHarvest(plant,plant);
                Assert.That(e.GetComponent<PendingHarvestComponent>(plant),Is.SameAs(pending));
                Assert.That(pending.Products,Has.Count.EqualTo(13));
                config.SetCVar(HarvestCVars.GridLimit,200);
                harvest.DoHarvest(plant,plant);
                Assert.That(e.HasComponent<PendingHarvestComponent>(plant),Is.False);
                Assert.That(e.EntityQuery<GrownHarvestProductComponent>().Count(),Is.EqualTo(13));
                Assert.That(holder.ReadyForHarvest,Is.False);
                Assert.That(tracker.CompletedCycles,Is.Zero);
                Assert.That(tracker.ReadyObserved,Is.False);
            }
            finally
            {
                config.SetCVar(HarvestCVars.GridLimit,HarvestCVars.GridLimit.DefaultValue);
            }
        });
        await pair.CleanReturnAsync();
    }
}
