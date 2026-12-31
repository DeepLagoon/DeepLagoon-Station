using System.Globalization;
using Content.Shared.Botany;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class BotanyBilingualTextTests
{
    [Test]
    public async Task NewSpeciesReagentsBottlesAndGeneLabelsHaveBothLocales()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            var loc = pair.Client.ResolveDependency<ILocalizationManager>();
            var old = loc.DefaultCulture!;
            try
            {
                foreach (var culture in new[] { "en-US", "ru-RU" })
                {
                    var selected = CultureInfo.GetCultureInfo(culture);
                    loc.SetCulture(selected);
                    loc.DefaultCulture = selected;

                    void Check(string key)
                    {
                        Assert.That(loc.TryGetString(key, out var value), Is.True, $"{culture}: {key}");
                        Assert.That(value, Is.Not.Empty.And.Not.EqualTo(key));
                        if (culture == "ru-RU")
                            Assert.That(value, Does.Match("[А-Яа-яЁё]"), $"{culture}: {key}");
                        else
                            Assert.That(value, Does.Not.Match("[А-Яа-яЁё]"), $"{culture}: {key}");
                    }

                    foreach (var entity in new[]
                    {
                        "DLBumanPlants", "DLBumanSeeds", "DLFoodBuman", "DLGrinderCryostasisModule",
                        "DLFoodCarrotAppleSlaw", "DLFoodCornPotatoChowder", "DLFoodRoastedEggplantSpread",
                        "FoodExpiredWaste", "PlantSelector", "DLHyperzineCoffeePlants", "DLPoisonDeathNettlePlants",
                        "DLThermoaloePlants", "DLThermoaloeSeeds", "DLThermoaloeLeaf",
                        "DLHyperzineCoffeeSeeds", "DLFoodHyperzineCoffee", "DLPoisonDeathNettleSeeds", "DLPoisonDeathNettle",
                    })
                    {
                        Check("ent-" + entity);
                        Check("ent-" + entity + ".desc");
                    }

                    foreach (var bottle in new[]
                    {
                        "EZNutrient", "Ethanol", "Hydrogen", "Left4Zed", "Nitrogen", "Phosphorus",
                        "Potassium", "RobustHarvest", "Toxin", "UnstableMutagen",
                    })
                    {
                        var key = "ent-" + bottle + "ChemistryBottle";
                        Check(key);
                        Assert.That(loc.GetString(key + ".desc"), Does.Contain("30"));
                        Check(key + ".desc");
                        Check(key + ".suffix");
                    }

                    foreach (var reagent in new[]
                    {
                        "bumanin", "botanical-thermogel", "aurelin", "fangsap", "harvest-oat-banana-smoothie",
                    })
                    {
                        Check("reagent-name-dl-" + reagent);
                        Check("reagent-desc-dl-" + reagent);
                    }

                    foreach (var gene in Enum.GetValues<PlantGene>())
                        Check("botany-gene-" + gene.ToString().ToLowerInvariant());
                    Check("research-technology-dl-bio-thermal-cultivation");
                    Check("dl-bio-project-unknown-species");
                }
            }
            finally
            {
                loc.DefaultCulture = old;
            }
        });
        await pair.CleanReturnAsync();
    }
}
