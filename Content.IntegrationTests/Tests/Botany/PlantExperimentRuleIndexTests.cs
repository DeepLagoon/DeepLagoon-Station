using System;
using System.Collections.Generic;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantExperimentRuleIndexTests
{
    [Test]
    public async Task HotReloadedRuleIsSeenByAlreadyPlantedCrop()
    {
        // This pair intentionally gets an extra prototype and is not reused.
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var experiments = e.System<PlantExperimentSystem>();
            var tray = e.SpawnEntity("hydroponicsTray", testMap.GridCoords);
            var tomato = e.SpawnEntity("TomatoPlants", testMap.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, tomato);
            var holder = e.GetComponent<PlantTrayComponent>(tray);
            var ev = new PlantReagentMetabolizedEvent("Nothing", 10f, 10f);
            e.EventBus.RaiseLocalEvent(tomato, ref ev);
            experiments.Update(0f);
            Assert.That(holder.PlantEntity, Is.EqualTo(tomato));

            var proto = pair.Server.ResolveDependency<IPrototypeManager>();
            var changed = new Dictionary<Type, HashSet<string>>();
            proto.LoadString("""
                - type: plantExperimentRule
                  id: DLTestRuleIndexReload
                  source: TomatoPlants
                  target: BloodTomatoPlants
                  kind: Nothing
                  quantity: 1
                """, changed: changed);
            proto.ReloadPrototypes(changed);
            e.EventBus.RaiseLocalEvent(tomato, ref ev);
            experiments.Update(0f);
            Assert.That(holder.PlantEntity, Is.Not.Null);
            Assert.That(e.GetComponent<MetaDataComponent>(holder.PlantEntity!.Value).EntityPrototype?.ID,
                Is.EqualTo("BloodTomatoPlants"));
        });
        await pair.CleanReturnAsync();
    }
}
