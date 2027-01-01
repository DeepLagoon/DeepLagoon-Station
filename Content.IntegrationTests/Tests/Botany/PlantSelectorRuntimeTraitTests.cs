#nullable enable annotations

using System;
using System.Linq;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorRuntimeTraitTests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: selector-runtime-test-tray
  components:
  - type: PlantTray
- type: entity
  id: selector-runtime-test-plant
  components:
  - type: Plant
    lifespan: 25
    maturation: 10
    production: 3
  - type: PlantHolder
  - type: PlantGrowth
    waterConsumption: 0.6
    nutrientConsumption: 0.75
  - type: PlantToxins
    toxinsTolerance: 4
    toxinUptakeDivisor: 10
";

    [Test]
    public async Task OperationalAgeAndToxinThresholdsAffectRealGrowthHealth()
    {
        await using var pair=await PoolManager.GetServerClient();
        var map=await pair.CreateTestMap();
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            var tray=e.SpawnEntity("selector-runtime-test-tray",map.GridCoords);
            var plant=e.SpawnEntity("selector-runtime-test-plant",map.GridCoords);
            var holder=e.GetComponent<PlantHolderComponent>(plant);
            var genes=e.GetComponent<PlantComponent>(plant);
            var growth=e.GetComponent<PlantGrowthComponent>(plant);
            var toxins=e.GetComponent<PlantToxinsComponent>(plant);
            holder.Age=26;
            holder.SkipAging=100;
            var trays=e.System<PlantTraySystem>();
            trays.AdjustToxin(tray,4.5f);
            var native=PlantOperationalStats.Native(genes,growth,toxins);
            var grow=new PlantGrowEvent(tray,native with {Lifespan=28,ToxinsTolerance=5,WaterConsumption=0,NutrientConsumption=0,AppliedSelectorState=true});
            e.EventBus.RaiseLocalEvent(plant,ref grow);
            Assert.That(holder.Health,Is.EqualTo(100));
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).ToxinLevel,Is.EqualTo(3.5f));
            Assert.That(genes.Lifespan,Is.EqualTo(25));
            Assert.That(toxins.ToxinsTolerance,Is.EqualTo(4));

            var originalDelta=4.5f-e.GetComponent<PlantTrayComponent>(tray).ToxinLevel;
            trays.AdjustToxin(tray,originalDelta);
            // Ordinary effects still compare the ordinary age and toxins without new genes.
            // Zero resource use for both test events isolates old age/toxin uptake.
            var ordinary=new PlantGrowEvent(tray,native with {WaterConsumption=0,NutrientConsumption=0});
            e.EventBus.RaiseLocalEvent(plant,ref ordinary);
            Assert.That(holder.Health,Is.EqualTo(95));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ResourceUseKeepsNativeRandomRollAndTrayMultiplier()
    {
        await using var pair=await PoolManager.GetServerClient();
        var map=await pair.CreateTestMap();
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            var trays=e.System<PlantTraySystem>();
            var sawWater=false; var sawNutrients=false;
            for(var i=0;i<16;i++)
            {
                var tray=e.SpawnEntity("selector-runtime-test-tray",map.GridCoords);
                var plant=e.SpawnEntity("selector-runtime-test-plant",map.GridCoords);
                var holder=e.GetComponent<PlantHolderComponent>(plant);
                holder.SkipAging=100;
                var genes=e.GetComponent<PlantComponent>(plant);
                var growth=e.GetComponent<PlantGrowthComponent>(plant);
                var toxins=e.GetComponent<PlantToxinsComponent>(plant);
                var trayData=e.GetComponent<PlantTrayComponent>(tray);
                var native=PlantOperationalStats.Native(genes,growth,toxins);
                var water=trayData.WaterLevel;var nutrients=trayData.NutritionLevel;
                var original=new PlantGrowEvent(tray,native);
                e.EventBus.RaiseLocalEvent(plant,ref original);
                var usedWater=water-trayData.WaterLevel;
                var usedNutrients=nutrients-trayData.NutritionLevel;
                sawWater |= usedWater>0.01f;
                sawNutrients |= usedNutrients>0.01f;
                trays.AdjustWater(tray,usedWater);
                trays.AdjustNutrient(tray,usedNutrients);
                // Same entity/tick -> same native seeded random rolls; both effective costs stay positive.
                var changed=new PlantGrowEvent(tray,native with {WaterConsumption=.4f,NutrientConsumption=.55f,AppliedSelectorState=true});
                e.EventBus.RaiseLocalEvent(plant,ref changed);
                Assert.That(water-trayData.WaterLevel,Is.EqualTo(usedWater>0.01f?.4f*trayData.TrayConsumptionMultiplier:0f).Within(.001f));
                Assert.That(nutrients-trayData.NutritionLevel,Is.EqualTo(usedNutrients>0.01f?.55f*trayData.TrayConsumptionMultiplier:0f).Within(.001f));
                Assert.That(growth.WaterConsumption,Is.EqualTo(.6f));
                Assert.That(growth.NutrientConsumption,Is.EqualTo(.75f));
            }
            Assert.That(sawWater && sawNutrients,Is.True,"Fixture must exercise both native consumption rolls.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RegenTurnsOneShotIntoRepeatWithoutRewritingOrdinaryHarvestType()
    {
        await using var pair=await PoolManager.GetServerClient();
        var map=await pair.CreateTestMap();
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            var trees=e.System<PlantSelectorMapSystem>();
            var botany=e.System<BotanySystem>();
            GenomeMap? found=null;GenomeNode? node=null;
            foreach(var species in new[]{"AmbrosiaVulgarisPlants","AmbrosiaDeusPlants","WheatPlants","PotatoPlants","AloePlants","CarrotPlants"})
            {
                if(!botany.TryGetPlantComponent<PlantHarvestComponent>(null,species,out var production) ||
                    production.HarvestRepeat!=HarvestType.NoRepeat || !trees.TryGetMap(species,out var current))
                    continue;
                node=current.Nodes.FirstOrDefault(n=>n.PropertyId=="regen");
                if(node is null)continue;
                found=current;break;
            }
            if(found is null||node is null){Assert.Ignore("This random round lacks a regen fixture.");return;}
            var tray=e.SpawnEntity("hydroponicsTray",map.GridCoords);
            var plant=e.SpawnEntity(found.SpeciesId,map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray,plant);
            var holder=e.GetComponent<PlantHolderComponent>(plant);
            holder.Age=20;holder.ReadyForHarvest=true;holder.YieldMod=1;
            var state=e.System<PlantSelectorStateSystem>().BindToMap(plant,found.RoundSeed,found.SpeciesId);
            state.OwnedNodes.Add(node.Id);
            var harvest=e.GetComponent<PlantHarvestComponent>(plant);
            Assert.That(harvest.HarvestRepeat,Is.EqualTo(HarvestType.NoRepeat));
            Assert.That(e.System<PlantSystem>().GetOperationalStats(plant).HarvestMode,Is.EqualTo(HarvestType.Repeat));
            e.System<PlantHarvestSystem>().DoHarvest(plant,plant);
            Assert.That(e.IsQueuedForDeletion(plant),Is.False);
            Assert.That(holder.ReadyForHarvest,Is.False);
            Assert.That(harvest.HarvestRepeat,Is.EqualTo(HarvestType.NoRepeat));
        });
        await pair.CleanReturnAsync();
    }
}
