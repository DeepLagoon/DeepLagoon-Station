using System.Linq;
using Content.Server.Lathe;
using Content.Server.Research.Systems;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BotanyServiceTechfabResearchTests
{
    [Test]
    public async Task ServiceTechfabExposesBotanyEquipmentOnlyAfterPaidResearch()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var research = e.System<ResearchSystem>();
            var lathes = e.System<LatheSystem>();
            var player = e.SpawnEntity("MobHuman", map.GridCoords);
            var server = e.SpawnEntity("ResearchAndDevelopmentServer", map.GridCoords);
            var console = e.SpawnEntity("ComputerResearchAndDevelopment", map.GridCoords);
            var techfab = e.SpawnEntity("ServiceTechFab", map.GridCoords);
            var protolathe = e.SpawnEntity("Protolathe", map.GridCoords);
            research.RegisterClient(console, server);
            research.RegisterClient(techfab, server);
            research.RegisterClient(protolathe, server);
            var basic = pair.Server.ProtoMan.Index<TechnologyPrototype>("BasicParts");
            var hydro = pair.Server.ProtoMan.Index<TechnologyPrototype>("Hydroponics");
            var thermal = pair.Server.ProtoMan.Index<TechnologyPrototype>("DLBioThermalCultivation");
            var bank = e.GetComponent<ResearchServerComponent>(server);
            research.ModifyServerPoints(server, basic.Cost + hydro.Cost + thermal.Cost - 1);

            void AssertAvailability(bool hydroUnlocked, bool thermalUnlocked)
            {
                foreach (var machine in new[] { techfab, protolathe })
                {
                    Assert.That(lathes.TryGetAvailableRecipes(machine, out var recipes), Is.True);
                    Assert.That(recipes!.Any(r => r.Id == "PlantSelector"), Is.EqualTo(hydroUnlocked));
                    Assert.That(recipes.Any(r => r.Id == "DLGrinderCryostasisModule"), Is.EqualTo(hydroUnlocked));
                    Assert.That(recipes.Any(r => r.Id == "DLThermoaloeStarterCultureRecipe"), Is.EqualTo(thermalUnlocked));
                    Assert.That(recipes.Any(r => r.Id == "DLThermoaloeSeedRecipe"), Is.False,
                        "The biomass-only recipe belongs to the biogenerator, not a regular printer.");
                }
            }

            AssertAvailability(false, false);
            Assert.That(research.UnlockTechnology(console, hydro, player), Is.False);
            AssertAvailability(false, false);
            Assert.That(research.UnlockTechnology(console, basic, player), Is.True);
            AssertAvailability(false, false);
            Assert.That(research.UnlockTechnology(console, hydro, player), Is.True);
            Assert.That(bank.Points, Is.EqualTo(thermal.Cost - 1));
            AssertAvailability(true, false);
            Assert.That(research.UnlockTechnology(console, thermal, player), Is.False);
            AssertAvailability(true, false);
            research.ModifyServerPoints(server, 1);
            Assert.That(research.UnlockTechnology(console, thermal, player), Is.True);
            Assert.That(bank.Points, Is.Zero);
            AssertAvailability(true, true);
        });
        await pair.CleanReturnAsync();
    }
}
