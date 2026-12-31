#nullable enable annotations

using System;
using System.Linq;
using Content.Server.Botany.Systems;
using Content.Server.Power.Components;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;
using Content.Shared.Botany.Selector.Map;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorSeedExtractionTests
{
    [TestPrototypes]
    private const string DeterministicExtractor = @"
- type: entity
  id: SelectorTestDeterministicSeedExtractor
  parent: SeedExtractor
  components:
  - type: SeedExtractor
    baseSeeds:
      min: 2
      max: 2
";

    [Test]
    public async Task ExtractorAppliesLearnedSeedBonusOnceAndCopiesRealGenetics()
    {
        await using var pair = await PoolManager.GetServerClient();
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e=pair.Server.EntMan;
            var maps=e.System<PlantSelectorMapSystem>();
            // Seed effects really vary by round/species. Pick a generated actual ordinary
            // fruit with a small seed node; don't inject a fake map or assert a static route.
            GenomeMap? map=null;
            GenomeNode? node=null;
            var speciesCandidates=new[]
            {
                "TomatoPlants","PotatoPlants","WheatPlants","BananaPlants","CarrotPlants",
                "OrangePlants","ApplePlants","CornPlants","AmbrosiaVulgarisPlants","CherryPlants"
            };
            foreach (var species in speciesCandidates)
            {
                if (!maps.TryGetMap(species,out var actual))
                    continue;
                var found=actual.Nodes.FirstOrDefault(n=>n.PropertyId=="seeds");
                if (found is null)
                    continue;
                map=actual;
                node=found;
                break;
            }
            Assert.That(map,Is.Not.Null);
            Assert.That(node,Is.Not.Null);
            var selectedMap=map ?? throw new InvalidOperationException("No seed map.");
            var selectedNode=node ?? throw new InvalidOperationException("No seed node.");
            var user=e.SpawnEntity("MobHuman",testMap.GridCoords);
            var extractor=e.SpawnEntity("SelectorTestDeterministicSeedExtractor",testMap.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(extractor).Powered=true;
            var plant=e.SpawnEntity(selectedMap.SpeciesId,testMap.GridCoords);
            var state=e.EnsureComponent<PlantSelectorStateComponent>(plant);
            state.RoundSeed=selectedMap.RoundSeed;state.SpeciesId=selectedMap.SpeciesId;
            state.OwnedNodes.Add(selectedNode.Id);
            e.System<BotanySystem>().SpawnProduce(plant,testMap.GridCoords,1);
            var fruit=e.EntityQueryEnumerator<ProduceComponent>();
            EntityUid produce=EntityUid.Invalid;
            while(fruit.MoveNext(out var uid,out var comp))
                if (comp.PlantProtoId?.Id==selectedMap.SpeciesId){produce=uid;break;}
            Assert.That(produce.Valid,Is.True);
            var before=e.EntityQuery<SeedComponent>().Count(s=>s.PlantProtoId.Id==selectedMap.SpeciesId);

            var first=new InteractUsingEvent(user,produce,extractor,testMap.GridCoords);
            e.EventBus.RaiseLocalEvent(extractor,first);
            Assert.That(first.Handled,Is.True);
            Assert.That(e.IsQueuedForDeletion(produce),Is.True);
            var seeds=e.EntityQuery<SeedComponent>().Where(s=>s.PlantProtoId.Id==selectedMap.SpeciesId).ToArray();
            Assert.That(seeds.Length-before,Is.EqualTo(3)); // native roll 2 + one learned seed
            foreach (var seed in seeds)
            {
                Assert.That(seed.PlantData,Is.Not.Null);
                var inherited=e.GetComponent<PlantSelectorStateComponent>(seed.PlantData!.Value);
                Assert.That(inherited.OwnedNodes,Does.Contain(selectedNode.Id));
                Assert.That(inherited.RoundSeed,Is.EqualTo(selectedMap.RoundSeed));
            }
            var replay=new InteractUsingEvent(user,produce,extractor,testMap.GridCoords);
            e.EventBus.RaiseLocalEvent(extractor,replay);
            Assert.That(e.EntityQuery<SeedComponent>().Count(s=>s.PlantProtoId.Id==selectedMap.SpeciesId),Is.EqualTo(seeds.Length));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NativeSeedlessnessStillRejectsExtractionWithoutConsumingFruit()
    {
        await using var pair=await PoolManager.GetServerClient();
        var testMap=await pair.CreateTestMap();
        await pair.Server.WaitAssertion(()=>{
            var e=pair.Server.EntMan;
            var user=e.SpawnEntity("MobHuman",testMap.GridCoords);
            var extractor=e.SpawnEntity("SeedExtractor",testMap.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(extractor).Powered=true;
            var plant=e.SpawnEntity("TomatoPlants",testMap.GridCoords);
            e.AddComponent<PlantTraitSeedlessComponent>(plant);
            e.System<BotanySystem>().SpawnProduce(plant,testMap.GridCoords,1);
            var fruits=e.EntityQueryEnumerator<ProduceComponent>();
            Assert.That(fruits.MoveNext(out var produce,out _),Is.True);
            var before=e.EntityQuery<SeedComponent>().Count();
            var ev=new InteractUsingEvent(user,produce,extractor,testMap.GridCoords);
            e.EventBus.RaiseLocalEvent(extractor,ev);
            Assert.That(e.IsQueuedForDeletion(produce),Is.False);
            Assert.That(e.EntityQuery<SeedComponent>().Count(),Is.EqualTo(before));
        });
        await pair.CleanReturnAsync();
    }
}
