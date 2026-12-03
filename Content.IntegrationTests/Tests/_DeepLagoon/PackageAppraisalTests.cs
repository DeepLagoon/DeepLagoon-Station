using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Content.Server.Cargo.Systems;
using Content.Shared.Storage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class PackageAppraisalTests
{
    [TestPrototypes]
    private const string Prototypes = """
        - type: entity
          id: DLPriceLeaf10
          components:
          - type: StaticPrice
            price: 10
        - type: entity
          id: DLPriceLeaf30
          components:
          - type: StaticPrice
            price: 30
        - type: entity
          id: DLPriceWeightedPackage
          components:
          - type: SpawnItemsOnUse
            items:
            - id: DLPriceLeaf10
              prob: 0.5
              amount: 2
              maxAmount: 4
            - id: DLPriceLeaf10
              prob: 1
              orGroup: choice
            - id: DLPriceLeaf30
              prob: 3
              orGroup: choice
            - prob: 0
              orGroup: empty
        - type: entity
          id: DLPriceNestedPackage
          components:
          - type: StaticPrice
            price: 9999
          - type: SpawnItemsOnUse
            items:
            - id: DLPriceWeightedPackage
              amount: 2
        """;

    [Test]
    public async Task NestedWeightedAppraisalDoesNotCreateOrDeleteEntities()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var package = entities.SpawnEntity("DLPriceNestedPackage", MapCoordinates.Nullspace);
            var created = 0;
            var deleted = 0;
            void Added(Entity<MetaDataComponent> _) => created++;
            void Deleted(Entity<MetaDataComponent> _) => deleted++;
            entities.EntityAdded += Added;
            entities.EntityDeleted += Deleted;
            try
            {
                var pricing = entities.System<PricingSystem>();
                for (var i = 0; i < 100; i++)
                    Assert.That(pricing.GetPrice(package), Is.EqualTo(80).Within(0.0001));
                Assert.That(created, Is.Zero, "Appraisal must not run entity initialization, including transient entities.");
                Assert.That(deleted, Is.Zero);
            }
            finally
            {
                entities.EntityAdded -= Added;
                entities.EntityDeleted -= Deleted;
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("PowerCellMedium")]
    [TestCase("ClothingOuterArmorBulletproof")]
    [TestCase("AmmoBox12_gaugeBuckshot")]
    [TestCase("FlashlightLantern")]
    [TestCase("WeaponPistolMk58")]
    [TestCase("JetpackMiniFilled")]
    public async Task PrototypeAppraisalPreservesInitializedContentsPrice(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var pricing = entities.System<PricingSystem>();
            var reference = entities.SpawnEntity(prototype, MapCoordinates.Nullspace);
            var expected = pricing.GetPrice(reference);
            var before = entities.EntityCount;
            var price = pricing.GetSpawnItemsPrice(reference, new List<EntitySpawnEntry> { new() { PrototypeId = prototype } });
            Assert.That(price, Is.EqualTo(expected).Within(0.001), prototype);
            Assert.That(entities.EntityCount, Is.EqualTo(before));
        });
        await pair.CleanReturnAsync();
    }
}
