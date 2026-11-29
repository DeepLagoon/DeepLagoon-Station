using System;
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.Salvage;
using Content.Server.Salvage.Expeditions;
using Content.Shared.Construction.Components;
using Content.Shared.Salvage;
using Content.Shared.Maps;
using Content.Shared._NF.Shipyard.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ExpeditionRtgSupplyIntegrationTests
{
    private sealed class FixedRoll(double roll) : Random
    {
        public override double NextDouble() => roll;
    }

    [TestCase(0.0)]
    [TestCase(0.9)]
    public async Task GenerationPassCountsNestedCratesAndDamagedVariantsOnceAndLeavesShipsAndLaterUnpacksAlone(double roll)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<SharedMapSystem>();
            var map = maps.CreateMap(out var mapId);
            e.EnsureComponent<MapGridComponent>(map);
            e.AddComponent<SalvageExpeditionComponent>(map).Difficulty = DifficultyRating.Extreme;
            var coords = new EntityCoordinates(map, Vector2.Zero);
            var types = new[] { "GeneratorRTG", "GeneratorRTGDamaged", "GeneratorRTGFlatpack", "GeneratorRTGDamagedFlatpack" };
            for (var i = 0; i < 16; i++) e.SpawnEntity(types[i % types.Length], coords);
            e.SpawnEntity("CrateEngineeringKitRtg", coords);
            var unrelated = e.SpawnEntity("SheetSteel1", coords);
            var ship = maps.CreateGridEntity(mapId);
            e.System<SharedTransformSystem>().SetWorldPosition(ship, new Vector2(100, 0));
            var deck = new Tile(pair.Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            maps.SetTile(ship, Vector2i.Zero, deck);
            e.EnsureComponent<ShipOwnershipComponent>(ship).OwnerUserId = new NetUserId(Guid.NewGuid());
            var shipGenerator = e.SpawnEntity("GeneratorRTG", new EntityCoordinates(ship, Vector2.Zero));
            var nativeGrid = maps.CreateGridEntity(mapId);
            e.System<SharedTransformSystem>().SetWorldPosition(nativeGrid, new Vector2(200, 0));
            maps.SetTile(nativeGrid, new Vector2i(4, 0), deck);
            e.EnsureComponent<ShipOwnershipComponent>(nativeGrid); // Neutral placeholder is not player ownership.
            e.SpawnEntity("GeneratorRTG", new EntityCoordinates(nativeGrid, new Vector2(4, 0)));
            var outside = maps.CreateMap(out _);
            var outsideGenerator = e.SpawnEntity("GeneratorRTG", new EntityCoordinates(outside, Vector2.Zero));
            var carriedLoot = e.SpawnEntity("GeneratorRTGFlatpack", new EntityCoordinates(outside, Vector2.Zero));
            e.EnsureComponent<ExpeditionLootOriginComponent>(carriedLoot).Expedition = outside;
            e.System<SharedTransformSystem>().SetCoordinates(carriedLoot, coords);
            int Count() => e.EntityQuery<TransformComponent, MetaDataComponent>(true).Count(pair =>
                pair.Item1.MapUid == map && pair.Item1.GridUid != ship.Owner && pair.Item2.EntityPrototype is { } prototype &&
                (!e.TryGetComponent<ExpeditionLootOriginComponent>(pair.Item1.Owner, out var origin) || origin.Expedition == map) &&
                types.Contains(prototype.ID));
            var original = Count();
            Assert.That(e.GetComponent<TransformComponent>(shipGenerator).GridUid, Is.EqualTo(ship.Owner),
                "The retained generator must actually be installed on the visiting ship, not relocated onto the surface.");
            Assert.That(original, Is.InRange(19, 21), "The actual storage-fill roll and a native loot grid must be included.");
            var policy = e.System<ExpeditionRtgSupplySystem>();
            _ = policy.ApplyGeneratedSupply(map, new FixedRoll(roll)).ToArray();
            var receipt = e.GetComponent<ExpeditionRtgSupplyComponent>(map);
            Assert.That(receipt.OriginalCount, Is.EqualTo(original));
            Assert.That(Count(), Is.EqualTo(roll < .5 ? Math.Max(1, original / 4) : 0));
            Assert.That(e.EntityExists(shipGenerator), Is.True);
            Assert.That(e.EntityExists(outsideGenerator), Is.True);
            Assert.That(e.EntityExists(carriedLoot), Is.True, "Accepted loot from another expedition cannot be rerolled.");
            Assert.That(e.EntityExists(unrelated), Is.True);
            var retained = Count();
            Assert.That(policy.ApplyGeneratedSupply(map, new FixedRoll(0.9)).ToArray(), Is.Empty);
            Assert.That(Count(), Is.EqualTo(retained));
            // Unpacking or building after arrival creates the machine normally; no recurring filter runs.
            var unpacked = e.SpawnEntity("GeneratorRTG", coords);
            _ = policy.ApplyGeneratedSupply(map, new FixedRoll(0.9)).ToArray();
            Assert.That(e.EntityExists(unpacked), Is.True);
            Assert.That(Count(), Is.EqualTo(retained + 1));
            Assert.That(policy.ApplyGeneratedSupply(outside, new FixedRoll(0.9)).ToArray(), Is.Empty);
            Assert.That(e.HasComponent<ExpeditionRtgSupplyComponent>(outside), Is.False);
            e.DeleteEntity(map); e.DeleteEntity(outside);
        });
        await pair.CleanReturnAsync();
    }
}
