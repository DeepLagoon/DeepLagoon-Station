using System.Globalization;
using System.Linq;
using Content.Server.Botany.Systems;
using Content.Server.Construction;
using Content.Server.Examine;
using Content.Server.Lathe;
using Content.Server.Lathe.Components;
using Content.Server.Materials;
using Content.Server.Power.Components;
using Content.Server.Research.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Research.Components;
using Content.Shared.Research.Prototypes;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BotanyResearchThermogelTests
{
    private const string Species = "DLThermoaloePlants";
    private const string Seed = "DLThermoaloeSeeds";
    private const string Gel = "DLBotanicalThermogel";
    private const string Recipe = "DLThermoaloeSeedRecipe";
    private const string Technology = "DLBioThermalCultivation";

    [TestPrototypes]
    private const string TestPrototype = @"
- type: entity
  id: DLThermogelTestCryoLathe
  parent: Protolathe
  components:
  - type: LatheHeatProducing
    energyPerSecond: -20000
";

    [Test]
    public async Task ResearchUnlockAllowsPaidStarterViaBiogeneratorOrProtolathe()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var research = e.System<ResearchSystem>();
            var lathes = e.System<LatheSystem>();
            var dbServer = e.SpawnEntity("ResearchAndDevelopmentServer", map.GridCoords);
            var generator = e.SpawnEntity("Biogenerator", map.GridCoords);
            var protolathe = e.SpawnEntity("Protolathe", map.GridCoords);
            var database = e.GetComponent<TechnologyDatabaseComponent>(dbServer);
            research.Sync(generator, dbServer, e.GetComponent<TechnologyDatabaseComponent>(generator));
            research.Sync(protolathe, dbServer, e.GetComponent<TechnologyDatabaseComponent>(protolathe));

            var tech = pair.Server.ProtoMan.Index<TechnologyPrototype>(Technology);
            var recipe = pair.Server.ProtoMan.Index<LatheRecipePrototype>(Recipe);
            Assert.That(recipe.Result!.Value.Id, Is.EqualTo(Seed));
            Assert.That(recipe.Materials["Biomass"], Is.EqualTo(15));
            Assert.That(tech.TechnologyPrerequisites, Does.Contain(new ProtoId<TechnologyPrototype>("Hydroponics")));
            Assert.That(research.IsTechnologyAvailable(database, tech), Is.False);
            Assert.That(lathes.TryGetAvailableRecipes(generator, out var before), Is.True);
            Assert.That(before!.Any(r => r.Id == Recipe), Is.False);
            const string starterRecipe = "DLThermoaloeStarterCultureRecipe";
            var starter = pair.Server.ProtoMan.Index<LatheRecipePrototype>(starterRecipe);
            Assert.That(starter.Result!.Value.Id, Is.EqualTo(Seed));
            Assert.That(starter.ResultCount, Is.EqualTo(1));
            Assert.That(starter.Materials["Gold"], Is.EqualTo(100));
            Assert.That(lathes.TryGetAvailableRecipes(protolathe, out var beforeProtolathe), Is.True);
            Assert.That(beforeProtolathe!.Any(r => r.Id == starterRecipe), Is.False);

            research.AddTechnology(dbServer, "Hydroponics");
            Assert.That(research.IsTechnologyAvailable(database, tech), Is.True);
            research.AddTechnology(dbServer, tech);
            research.Sync(generator, dbServer, e.GetComponent<TechnologyDatabaseComponent>(generator));
            research.Sync(protolathe, dbServer, e.GetComponent<TechnologyDatabaseComponent>(protolathe));
            Assert.That(lathes.TryGetAvailableRecipes(generator, out var after), Is.True);
            Assert.That(after!.Any(r => r.Id == Recipe), Is.True);
            Assert.That(lathes.TryGetAvailableRecipes(protolathe, out var wrongMachine), Is.True);
            Assert.That(wrongMachine!.Any(r => r.Id == Recipe), Is.False);
            Assert.That(wrongMachine!.Any(r => r.Id == starterRecipe), Is.True);
            Assert.That(after!.Any(r => r.Id == starterRecipe), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HarvestProducesSpeciesBoundGelAndReproducesThroughNormalSeeds()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var trays = e.System<PlantTraySystem>();
            var botany = e.System<BotanySystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var seedPacket = e.SpawnEntity(Seed, map.GridCoords);
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var planting = new PlantingSeedAttemptEvent((seedPacket, e.GetComponent<SeedComponent>(seedPacket)), user);
            e.EventBus.RaiseLocalEvent(tray, ref planting);
            var plant = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            var chemical = e.GetComponent<PlantChemicalsComponent>(plant).Chemicals[Gel];
            Assert.That(chemical.SpeciesOnly?.Id, Is.EqualTo(Species));
            Assert.That(chemical.GetAmount(e.GetComponent<PlantComponent>(plant).Potency), Is.EqualTo(FixedPoint2.New(3)));
            Assert.That(e.System<PlantSelectorMapSystem>().TryGetMap(Species, out var genome), Is.True);
            Assert.That(genome!.SpeciesId, Is.EqualTo(Species));

            var tomatoTray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var tomato = e.SpawnEntity("TomatoPlants", map.GridCoords);
            trays.PlantingPlantInTray(tomatoTray, tomato);
            for (var attempt = 0; attempt < 32; attempt++)
            {
                var pollen = new PlantCrossPollinateEvent(plant, new EntProtoId(Species));
                e.EventBus.RaiseLocalEvent(tomato, ref pollen);
            }
            var tomatoChemicals = e.GetComponent<PlantChemicalsComponent>(tomato).Chemicals;
            Assert.That(tomatoChemicals.ContainsKey(Gel), Is.False);

            botany.SpawnProduce(plant, map.GridCoords, 2);
            var leaves = e.EntityQuery<ProduceComponent>().Where(p => p.PlantProtoId?.Id == Species).ToArray();
            Assert.That(leaves, Has.Length.EqualTo(2));
            Assert.That(solutions.TryGetSolution(leaves[0].Owner, leaves[0].TargetSolution, out _, out var harvest), Is.True);
            Assert.That(harvest!.GetTotalPrototypeQuantity(Gel), Is.EqualTo(FixedPoint2.New(3)));

            // Actual industrial grinding delivers at most the real harvested quantity.
            var grinder = e.SpawnEntity("ReagentGrinderIndustrial", map.GridCoords);
            Assert.That(solutions.TryGetSolution(grinder, "output", out _, out var ground), Is.True);
            e.System<MaterialReclaimerSystem>().Reclaim(grinder, leaves[0].Owner);
            Assert.That(e.IsQueuedForDeletion(leaves[0].Owner), Is.True);
            Assert.That(ground!.GetTotalPrototypeQuantity(Gel), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(ground.GetTotalPrototypeQuantity(Gel), Is.LessThanOrEqualTo(FixedPoint2.New(3)));
            Assert.That(ground.GetTotalPrototypeQuantity("Nutriment"), Is.EqualTo(FixedPoint2.Zero));

            // End-to-end use of the REAL extracted reagent in the existing lubricant system.
            var energyLathe = e.SpawnEntity("ProtolatheHyperConvection", map.GridCoords);
            Assert.That(solutions.TryGetSolution(energyLathe, "lube", out var reservoir, out var contents), Is.True);
            Assert.That(solutions.TryGetSolution(grinder, "output", out var groundEntity), Is.True);
            var transferred = solutions.SplitSolution(groundEntity!.Value, ground.Volume);
            Assert.That(solutions.TryTransferSolution(reservoir!.Value, transferred, transferred.Volume), Is.True);
            var amountBefore = contents!.GetTotalPrototypeQuantity(Gel);
            Assert.That(amountBefore, Is.GreaterThanOrEqualTo(FixedPoint2.FromCents(20)));
            var heat = e.GetComponent<LatheHeatProducingComponent>(energyLathe);
            Assert.That(e.System<LatheSystem>().ReduceHeatWithThermogel((energyLathe, heat)),
                Is.EqualTo(12000f).Within(0.1f));
            Assert.That(contents.GetTotalPrototypeQuantity(Gel), Is.EqualTo(amountBefore - FixedPoint2.FromCents(20)));

            // Ordinary seed extraction uses the other real harvested leaf, and
            // an offspring planted from that packet retains the species chemistry.
            var extractor = e.SpawnEntity("SeedExtractor", map.GridCoords);
            e.GetComponent<ApcPowerReceiverComponent>(extractor).Powered = true;
            var extraction = new InteractUsingEvent(user, leaves[1].Owner, extractor, map.GridCoords);
            e.EventBus.RaiseLocalEvent(extractor, extraction);
            Assert.That(e.IsQueuedForDeletion(leaves[1].Owner), Is.True);
            var offspringSeed = e.EntityQuery<SeedComponent>().First(s => s.PlantProtoId.Id == Species && s.Owner != seedPacket);
            var offspringTray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plantOffspring = new PlantingSeedAttemptEvent((offspringSeed.Owner, offspringSeed), user);
            e.EventBus.RaiseLocalEvent(offspringTray, ref plantOffspring);
            var offspring = e.GetComponent<PlantTrayComponent>(offspringTray).PlantEntity!.Value;
            var inherited = e.GetComponent<PlantChemicalsComponent>(offspring).Chemicals[Gel];
            Assert.That(inherited.SpeciesOnly?.Id, Is.EqualTo(Species));
            Assert.That(inherited.GetAmount(10), Is.EqualTo(FixedPoint2.New(3)));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HotLatheMovesThermogelInfoToExistingUpgradeVerbOnly()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var observer = e.SpawnEntity("MobHuman", map.GridCoords);
            var hyper = e.SpawnEntity("ProtolatheHyperConvection", map.GridCoords);
            var regular = e.SpawnEntity("Protolathe", map.GridCoords);
            var cryo = e.SpawnEntity("DLThermogelTestCryoLathe", map.GridCoords);
            var heat = e.GetComponent<LatheHeatProducingComponent>(hyper);
            var solutions = e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(hyper, "lube", out var reservoir, out var lube), Is.True);
            Assert.That(lube!.Volume, Is.EqualTo(FixedPoint2.Zero));
            foreach (var other in new[] { regular, cryo })
            {
                Assert.That(solutions.TryGetSolution(other, "lube", out var otherReservoir, out _), Is.True);
                Assert.That(solutions.TryAddReagent(otherReservoir!.Value, Gel, 10), Is.True);
            }
            var examine = e.System<ExamineSystem>();
            var verbs = e.System<SharedVerbSystem>();
            var loc = pair.Server.ResolveDependency<ILocalizationManager>();
            var oldCulture = loc.DefaultCulture!;
            try
            {
                // The construction system's existing Upgrades verb builds this exact localized
                // message from UpgradeExamineEvent and sends it as the tooltip on activation.
                FormattedMessage UpgradeMessage(EntityUid machine)
                {
                    var message = new FormattedMessage();
                    e.EventBus.RaiseLocalEvent(machine, new UpgradeExamineEvent(ref message));
                    return FormattedMessage.FromMarkupOrThrow(message.ToMarkup().TrimEnd('\n'));
                }

                void Check(FixedPoint2 expectedAmount)
                {
                    foreach (var culture in new[] { "en-US", "ru-RU" })
                    {
                        loc.SetCulture(CultureInfo.GetCultureInfo(culture));
                        var text = examine.GetExamineText(hyper, observer).ToString();
                        var expectedMarkup = FormattedMessage.FromMarkupOrThrow(loc.GetString("dl-lathe-thermogel-status"));
                        var expectedStatus = expectedMarkup.ToString();
                        // Generic solution recognition and spill hints stay in the normal examine.
                        Assert.That(text, Does.Contain(loc.GetString("spill-examine-is-spillable")), culture);
                        if (expectedAmount > FixedPoint2.Zero)
                        {
                            Assert.That(text, Does.Contain(loc.GetString("reagent-physical-desc-viscous")), culture);
                            Assert.That(text, Does.Contain(loc.GetString("reagent-name-dl-botanical-thermogel")), culture);
                        }
                        else
                            Assert.That(text, Does.Contain(loc.GetString("shared-solution-container-component-on-examine-empty-container")), culture);
                        Assert.That(text, Does.Not.Contain(expectedStatus), culture);

                        var upgradeMessage = UpgradeMessage(hyper);
                        var upgrade = upgradeMessage.ToString();
                        Assert.That(upgrade, Does.Contain(expectedStatus), culture);
                        Assert.That(upgradeMessage.ToMarkup(), Does.Contain(expectedMarkup.ToMarkup()), culture);
                        Assert.That(upgrade, Does.Not.Contain("Thermogel:").And.Not.Contain("Термогель:"), culture);
                        Assert.That(upgrade, Does.Contain(loc.GetString("lathe-component-upgrade-speed")).IgnoreCase, culture);
                        Assert.That(upgrade, Does.Contain(loc.GetString("lathe-component-upgrade-material-use")).IgnoreCase, culture);
                        var upgradeVerbName = loc.GetString("machine-upgrade-examinable-verb-text");
                        Assert.That(verbs.GetLocalVerbs(hyper, observer, typeof(ExamineVerb), force: true)
                            .Count(v => v.Text == upgradeVerbName), Is.EqualTo(1), culture);
                        // Even if gel is poured into ordinary or cryo lathes, it provides no heat reduction.
                        Assert.That(UpgradeMessage(regular).ToString(), Does.Not.Contain(expectedStatus), culture);
                        Assert.That(UpgradeMessage(cryo).ToString(), Does.Not.Contain(expectedStatus), culture);
                    }
                }

                Check(FixedPoint2.Zero);
                Assert.That(solutions.TryAddReagent(reservoir!.Value, Gel, 10), Is.True);
                Check(FixedPoint2.New(10));
                Assert.That(lube.GetTotalPrototypeQuantity(Gel), Is.EqualTo(FixedPoint2.New(10)), "Reading either tooltip must not consume gel.");
                Assert.That(e.System<LatheSystem>().ReduceHeatWithThermogel((hyper, heat)), Is.EqualTo(12000f).Within(.1f));
                Assert.That(lube.GetTotalPrototypeQuantity(Gel), Is.EqualTo(FixedPoint2.New(9.8f)));
                Check(FixedPoint2.New(9.8f));
            }
            finally
            {
                loc.DefaultCulture = oldCulture;
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PositiveHeatConsumesExactGelWhilePartialAndEmptyDosesNeverCreateCooling()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var lathes = e.System<LatheSystem>();
            var solutions = e.System<SharedSolutionContainerSystem>();
            var hyper = e.SpawnEntity("ProtolatheHyperConvection", map.GridCoords);
            var comp = e.GetComponent<LatheHeatProducingComponent>(hyper);
            Assert.That(solutions.TryGetSolution(hyper, "lube", out var sol, out var lube), Is.True);
            Assert.That(solutions.TryAddReagent(sol!.Value, Gel, FixedPoint2.FromCents(30)), Is.True);
            Assert.That(solutions.TryAddReagent(sol.Value, "Water", 10), Is.True);
            Assert.That(lathes.ReduceHeatWithThermogel((hyper, comp)), Is.EqualTo(12000f).Within(0.1f));
            Assert.That(lube!.GetTotalPrototypeQuantity(Gel), Is.EqualTo(FixedPoint2.FromCents(10)));
            Assert.That(lathes.ReduceHeatWithThermogel((hyper, comp)), Is.EqualTo(21000f).Within(0.1f));
            Assert.That(lube.GetTotalPrototypeQuantity(Gel), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(lathes.ReduceHeatWithThermogel((hyper, comp)), Is.EqualTo(30000f).Within(0.1f));
            Assert.That(lube.GetTotalPrototypeQuantity("Water"), Is.EqualTo(FixedPoint2.New(10)));

            // A standard lathe is unaffected; it has no heat-producing component.
            var regular = e.SpawnEntity("Protolathe", map.GridCoords);
            Assert.That(e.HasComponent<LatheHeatProducingComponent>(regular), Is.False);

            // Never enhance a cryo upgrade or consume gel on its negative heat.
            var cryo = e.SpawnEntity("DLThermogelTestCryoLathe", map.GridCoords);
            Assert.That(solutions.TryGetSolution(cryo, "lube", out var cryoSol, out var cryoLube), Is.True);
            Assert.That(solutions.TryAddReagent(cryoSol!.Value, Gel, 1), Is.True);
            Assert.That(lathes.ReduceHeatWithThermogel((cryo, e.GetComponent<LatheHeatProducingComponent>(cryo))), Is.EqualTo(-20000f));
            Assert.That(cryoLube!.GetTotalPrototypeQuantity(Gel), Is.EqualTo(FixedPoint2.New(1)));
        });
        await pair.CleanReturnAsync();
    }
}
