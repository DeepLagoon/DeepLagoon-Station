using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.VendingMachines;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Cargo.Prototypes;
using Content.Shared.Preferences;
using Content.Shared.VendingMachines;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class JitterbugStarterMarketTests
{
    [Test]
    public async Task OrdinaryBotanistCanSeeAFreeFiniteStarterBasketInTheActualShipStock()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var e = server.EntMan;
            var prototypes = server.ResolveDependency<IPrototypeManager>();
            var ship = prototypes.Index<VesselPrototype>("Jitterbug");
            var maps = e.System<SharedMapSystem>();
            maps.CreateMap(out var mapId);
            try
            {
                Assert.That(e.System<MapLoaderSystem>().TryLoadGrid(mapId, ship.ShuttlePath, out var loaded), Is.True);
                var grid = loaded!.Value.Owner;
                EntityUid Instance(string id) => e.EntityQuery<MetaDataComponent, TransformComponent>()
                    .Single(item => item.Item1.EntityPrototype?.ID == id && item.Item2.GridUid == grid).Item1.Owner;
                var nutri = Instance("VendingMachineNutri");
                var seeds = Instance("VendingMachineSeeds");
                var vending = e.System<VendingMachineSystem>();
                // No privileged ID, bank refill, tampering, or power modifications.
                // This tests the real stock, access gate and authoritative pricing
                // function, NOT dispensing items or commissioning the ship's generator.
                var player = e.SpawnEntity("MobHuman", new EntityCoordinates(grid, new Vector2(0.5f, 2.5f)));
                var nutriComponent = e.GetComponent<VendingMachineComponent>(nutri);
                var seedComponent = e.GetComponent<VendingMachineComponent>(seeds);
                Assert.That(nutriComponent.RequiresCash, Is.False);
                Assert.That(seedComponent.RequiresCash, Is.False);
                Assert.That(vending.IsAuthorized(nutri, player, nutriComponent), Is.True);
                Assert.That(vending.IsAuthorized(seeds, player, seedComponent), Is.True);

                var available = vending.GetAvailableInventory(nutri, nutriComponent);
                Assert.That(available.Any(entry => entry.ID == "UnstableMutagenChemistryBottle"), Is.False);
                Assert.That(available.Any(entry => entry.ID == "Left4ZedChemistryBottle"), Is.False);
                var basket = (long) 0;
                foreach (var (vendor, component, name, count, initialStock) in new[]
                {
                    (seeds, seedComponent, "WheatSeeds", 2, 5u),
                    (seeds, seedComponent, "TomatoSeeds", 2, 5u),
                    (seeds, seedComponent, "PotatoSeeds", 1, 5u),
                    (nutri, nutriComponent, "BoxAgrichem", 1, 1u),
                    (nutri, nutriComponent, "EZNutrientChemistryBottle", 1, 3u),
                    (nutri, nutriComponent, "RobustHarvestChemistryBottle", 1, 8u),
                    (nutri, nutriComponent, "BoxMouthSwab", 1, 1u)
                })
                {
                    var entry = vending.GetAvailableInventory(vendor, component)
                        .Single(item => item.ID == name);
                    Assert.That(entry.Type, Is.EqualTo(InventoryType.Regular));
                    Assert.That(entry.Amount, Is.EqualTo(initialStock));
                    var price = vending.GetPurchasePrice(vendor, prototypes.Index<EntityPrototype>(name), component);
                    Assert.That(price, Is.Zero);
                    basket += price * (long) count;
                    TestContext.Out.WriteLine($"{name}: quote {price} SP, stock {entry.Amount}, requested {count}.");
                }
                // Free onboard stock does not imply free external restocking.
                var remaining = HumanoidCharacterProfile.DefaultBalance - ship.Price;
                Assert.That(basket, Is.Zero);
                Assert.That(remaining, Is.GreaterThan(0));
                TestContext.Out.WriteLine($"New-profile balance {HumanoidCharacterProfile.DefaultBalance}, hull {ship.Price}, " +
                    $"remaining before other costs {remaining}, starter-basket quote {basket}.");
                foreach (var id in new[] {"CrateVendingMachineRestockNutriMax", "CrateVendingMachineRestockSeeds", "ChemistryP", "ChemistryS"})
                {
                    var product = prototypes.Index<CargoProductPrototype>(id);
                    Assert.That(product.Group, Is.EqualTo("market"));
                    Assert.That(product.Cost, Is.GreaterThan(0));
                    TestContext.Out.WriteLine($"{id}: base cargo price {product.Cost}.");
                }
            }
            finally
            {
                maps.DeleteMap(mapId);
            }
        });
        await pair.CleanReturnAsync();
    }
}
