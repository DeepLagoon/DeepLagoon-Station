using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Examine;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared.Damage;
using Content.Shared.Light.Components;
using Content.Shared.Maps;
using Content.Shared.Mobs.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.SurveillanceCamera.Components;
using Content.Shared.Tag;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed partial class ThrusterExhaustTests
{
    [RegisterComponent]
    public sealed partial class ForwardedExhaustProbeComponent : Component;

    public sealed class ForwardedExhaustProbeSystem : EntitySystem
    {
        public EntityUid? Wall;
        public EntityUid? Decoration;
        public int ForwardedHits;

        public override void Initialize()
            => SubscribeLocalEvent<ForwardedExhaustProbeComponent, BeforeDamageChangedEvent>(OnDamage);

        private void OnDamage(EntityUid uid, ForwardedExhaustProbeComponent component, ref BeforeDamageChangedEvent args)
        {
            if (uid != Wall || Decoration is not { } target)
                return;

            ForwardedHits++;
            EntityManager.System<DamageableSystem>().TryChangeDamage(target, args.Damage, origin: args.Origin);
        }
    }

    [TestCase(0)]
    [TestCase(90)]
    [TestCase(180)]
    [TestCase(270)]
    public async Task ExhaustDamagesStructuresButPreservesGrillesAndFloor(int degrees)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var maps = entities.System<SharedMapSystem>();
            var transforms = entities.System<SharedTransformSystem>();
            var tiles = new List<(Vector2i, Tile)>();
            for (var x = -4; x <= 4; x++)
            for (var y = -4; y <= 4; y++)
                tiles.Add((new Vector2i(x, y), map.Tile.Tile));
            maps.SetTiles(map.Grid, tiles);
            transforms.SetLocalRotation(map.Grid, Angle.FromDegrees(31));

            var rotation = Angle.FromDegrees(degrees);
            var position = new Vector2(0.5f, 0.5f);
            EntityCoordinates At(float x, float y) => new(map.Grid, position + rotation.RotateVec(new Vector2(x, y)));
            var source = entities.SpawnEntity("DebugThruster", At(0, 0));
            transforms.SetLocalRotation(source, rotation);
            var hit = new List<EntityUid>();
            foreach (var prototype in new[] { "WallSolid", "ComputerShuttle", "Thruster", "GasVolumePump", "CrateGenericSteel", "ThrusterUnanchored" })
                hit.Add(entities.SpawnEntity(prototype, At(0, 1)));
            foreach (var prototype in new[] { "Window", "WindowDirectional", "WindowDiagonal", "ReinforcedWindow",
                         "PlasmaReinforcedWindowDirectional", "UraniumReinforcedWindowDirectional", "PlastitaniumWindow",
                         "N14Window", "ShuttleWindow", "TintedWindow" })
            {
                var window = entities.SpawnAttachedTo(prototype, At(0, 1));
                transforms.SetLocalRotation(window, rotation);
                hit.Add(window);
            }

            var safe = new List<EntityUid>();
            foreach (var prototype in new[] { "Grille", "GrilleBroken", "GrilleDiagonal", "Catwalk", "CatwalkMono", "DarkCatwalkMono", "WhiteCatwalkMono",
                         "WallArmorAddonSolid", "WallArmorAddonSolidCornerL", "WallArmorAddonSolidCornerR",
                         "WallArmorAddonSolidBroken", "WallArmorAddonSolidBrokenCornerL", "WallArmorAddonSolidBrokenCornerR",
                         "GasPassiveVent",
                         "GreebleAntenna1", "GreebleAntenna2", "GreebleRadarpanel2", "GreebleRadiator1",
                         "SurveillanceCameraGeneral", "SurveillanceCameraTSF", "SurveillanceCameraConstructed",
                         "Poweredlight", "PoweredlightExterior", "PoweredStrobeRedEnabled", "PoweredLightPostSmall",
                         "AlwaysPoweredWallLight", "AlwaysPoweredStrobeLight", "LightBulb", "LightTube",
                         "Railing", "RailingCorner", "RailingCornerSmall", "RailingRound",
                         "SignElectricalMed", "SignScience", "SignDirectionalAtmos", "BarSign",
                         "GasPressurePump", "GasPressurePumpOnMax", "GasPressurePumpAlt1", "GasPressurePumpAlt2",
                         "GasPressureRegulator", "GasPressureRegulatorAlt1", "GasPressureRegulatorAlt2" })
                safe.Add(entities.SpawnEntity(prototype, At(0, 1)));
            safe.Add(entities.SpawnEntity("WallSolid", At(0, -1)));
            safe.Add(entities.SpawnEntity("WallSolid", At(2, 1)));

            // Contained machine parts must not be burned through their casing.
            var container = entities.System<SharedContainerSystem>().EnsureContainer<Container>(hit[4], "exhaust-test");
            var contained = entities.SpawnEntity("ThrusterUnanchored", At(0, 1));
            Assert.That(entities.System<SharedContainerSystem>().Insert(contained, container), Is.True);
            var sourceDamage = entities.GetComponent<DamageableComponent>(source).TotalDamage;

            Fire(entities, source);

            foreach (var target in hit)
            {
                if (entities.Deleted(target))
                    continue;
                Assert.That(entities.GetComponent<DamageableComponent>(target).TotalDamage.Float(), Is.GreaterThan(0),
                    entities.GetComponent<MetaDataComponent>(target).EntityPrototype!.ID);
            }
            foreach (var target in safe)
                Assert.That(entities.GetComponent<DamageableComponent>(target).TotalDamage.Float(), Is.EqualTo(0),
                    entities.GetComponent<MetaDataComponent>(target).EntityPrototype!.ID);
            Assert.That(entities.GetComponent<DamageableComponent>(source).TotalDamage, Is.EqualTo(sourceDamage));
            Assert.That(entities.GetComponent<DamageableComponent>(contained).TotalDamage.Float(), Is.EqualTo(0));
            foreach (var (indices, tile) in tiles)
                Assert.That(maps.GetTileRef(map.Grid, map.Grid.Comp, indices).Tile, Is.EqualTo(tile));

            var wall = hit[0];
            var before = entities.GetComponent<DamageableComponent>(wall).TotalDamage;
            var system = entities.System<ThrusterSystem>();
            system.DisableLinearThrusters(entities.GetComponent<ShuttleComponent>(map.Grid));
#pragma warning disable RA0002 // Fixture makes the next exhaust pulse due without changing production cooldowns.
            entities.GetComponent<ThrusterComponent>(source).NextFire = TimeSpan.Zero;
#pragma warning restore RA0002
            system.Update(0f);
            Assert.That(entities.GetComponent<DamageableComponent>(wall).TotalDamage, Is.EqualTo(before));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("SmallThruster", 0, 0)]
    [TestCase("Thruster", 90, 0)]
    [TestCase("ThrusterLarge", 180, 1)]
    [TestCase("Thruster3x3", 270, 2)]
    public async Task ClearanceChecksEveryLaneAcrossGapsAndRecovers(string prototype, int degrees, int lastLane)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var maps = entities.System<SharedMapSystem>();
            var transforms = entities.System<SharedTransformSystem>();
            var thrusters = entities.System<ThrusterSystem>();
            var lattice = new Tile(pair.Server.ResolveDependency<ITileDefinitionManager>()["Lattice"].TileId);
            transforms.SetLocalRotation(map.Grid, Angle.FromDegrees(31));
            var rotation = Angle.FromDegrees(degrees);
            Vector2i At(int lane, int row) =>
                (rotation.RotateVec(new Vector2(lane, row)) + new Vector2(0.5f)).Floored();
            EntityCoordinates Center(int lane, int row) => new(map.Grid, At(lane, row) + new Vector2(0.5f));

            // A U-shaped hull. The third row is beyond a gap, and the fourth is beyond every plume.
            var tiles = new List<(Vector2i, Tile)>();
            for (var x = -1; x <= lastLane + 1; x++)
            for (var y = 0; y <= 4; y++)
            {
                if (y == 0 || x == -1 || x == lastLane + 1)
                    tiles.Add((At(x, y), map.Tile.Tile));
                else if (y != 2)
                    tiles.Add((At(x, y), lattice));
            }
            maps.SetTiles(map.Grid, tiles);
            entities.SpawnAttachedTo("Grille", Center(lastLane, 1));
            entities.SpawnAttachedTo("Catwalk", Center(lastLane, 1));
            var source = entities.SpawnAttachedTo(prototype, Center(0, 0));
            transforms.SetLocalRotation(source, rotation);
            var engine = entities.GetComponent<ThrusterComponent>(source);
            entities.GetComponent<ApcPowerReceiverComponent>(source).Powered = true;
            thrusters.EnableThruster(source, engine);
            var shuttle = entities.GetComponent<ShuttleComponent>(map.Grid);
            var direction = (int) rotation.GetCardinalDir() / 2;
            var full = engine.Thrust;
            void Check(float thrust, string scenario)
            {
                thrusters.Update(0f);
                Assert.That(shuttle.LinearThrust[direction], Is.EqualTo(thrust).Within(0.001), scenario);
                Assert.That(shuttle.AccelerationLinearThrust[direction], Is.EqualTo(thrust).Within(0.001), scenario);
                Assert.That(engine.Thrust, Is.EqualTo(full), "Obstructions must not change installed parts");
            }

            Check(full, "Open grilles, catwalks and lattice");
            foreach (var row in new[] { 1, 3, 4 })
            {
                maps.SetTile(map.Grid, At(lastLane, row), map.Tile.Tile);
                Check(full, $"Solid floor in lane {lastLane}, row {row}");
                maps.SetTile(map.Grid, At(lastLane, row), lattice);
                Check(full, "Floor removed");
            }

            var wall = entities.SpawnAttachedTo("WallSolid", Center(lastLane, 4));
            var seal = entities.GetComponent<AirtightComponent>(wall);
            Check(full / 3, "Wall on lattice beyond empty space");
            entities.System<AirtightSystem>().SetAirblocked((wall, seal), false);
            Check(full, "Opened");
            entities.System<AirtightSystem>().SetAirblocked((wall, seal), true);
            Check(full / 3, "Closed again");
            entities.DeleteEntity(wall);
            Check(full, "Wall removed");

            maps.SetTile(map.Grid, At(lastLane, 3), map.Tile.Tile);
            Check(full, "Plating alone before power cycle");
            entities.SpawnAttachedTo("WallSolid", Center(lastLane, 3));
            Check(full / 3, "Blocked before power cycle");
            thrusters.DisableThruster(source, engine);
            Check(0, "Disabled");
            thrusters.EnableThruster(source, engine);
            Check(full / 3, "Enabled while still blocked");
            transforms.SetLocalRotation(source, rotation.Opposite());
            Check(0, "Old direction after rotation");
            Assert.That(shuttle.LinearThrust[(direction + 2) % 4], Is.EqualTo(full).Within(0.001));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PlatingFloorsAndOpenLatticesAllowFullThrust()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var maps = entities.System<SharedMapSystem>();
            var system = entities.System<ThrusterSystem>();
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var tiles = pair.Server.ResolveDependency<ITileDefinitionManager>();
            var source = entities.SpawnAttachedTo("DebugThruster", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var engine = entities.GetComponent<ThrusterComponent>(source);
            system.EnableThruster(source, engine);
            var shuttle = entities.GetComponent<ShuttleComponent>(map.Grid);
            var exhaust = new Vector2i(0, 1);
            var lattices = prototypes.EnumeratePrototypes<ContentTileDefinition>()
                .Where(tile => prototypes.EnumerateAllParents<ContentTileDefinition>(tile.ID, includeSelf: true)
                    .Any(parent => parent.id is "Lattice" or "TrainLattice"))
                .Select(tile => tile.ID).ToArray();
            Assert.That(lattices, Does.Contain("Lattice").And.Contain("TrainLattice").And.Contain("LatticeCornerNE"));
            foreach (var id in lattices.Concat(new[] { "PlatingHalfTiltNEWUpper", "Plating", "FloorSteel", "FloorTechMaint3" }))
            {
                maps.SetTile(map.Grid, exhaust, new Tile(tiles[id].TileId));
                system.Update(0f);
                Assert.That(shuttle.LinearThrust[0], Is.EqualTo(engine.Thrust).Within(0.001), id);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OnlyObstructedEngineLosesThrustAndShiftsCenter()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var maps = entities.System<SharedMapSystem>();
            maps.SetTile(map.Grid, new Vector2i(1, 0), map.Tile.Tile);
            maps.SetTile(map.Grid, new Vector2i(0, 1), map.Tile.Tile);
            var system = entities.System<ThrusterSystem>();
            var left = entities.SpawnAttachedTo("DebugThruster", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var right = entities.SpawnAttachedTo("DebugThruster", new EntityCoordinates(map.Grid, 1.5f, 0.5f));
            var engine = entities.GetComponent<ThrusterComponent>(left);
            system.EnableThruster(left, engine);
            system.EnableThruster(right, entities.GetComponent<ThrusterComponent>(right));
            var shuttle = entities.GetComponent<ShuttleComponent>(map.Grid);
            var examine = entities.System<ExamineSystem>();
            Assert.That(shuttle.LinearThrust[0], Is.EqualTo(engine.Thrust * 2).Within(0.001));
            Assert.That(examine.GetExamineText(left, left).ToString(), Does.Not.Contain("1/3"));
            var wall = entities.SpawnAttachedTo("WallSolid", new EntityCoordinates(map.Grid, 0.5f, 1.5f));
            system.Update(0f);
            Assert.That(shuttle.LinearThrust[0], Is.EqualTo(engine.Thrust * 4 / 3).Within(0.001));
            Assert.That(shuttle.CenterOfThrust[0].X, Is.EqualTo(1.25f).Within(0.001));
            Assert.That(examine.GetExamineText(left, left).ToString(), Does.Contain("1/3"));
            Assert.That(examine.GetExamineText(right, right).ToString(), Does.Not.Contain("1/3"));
            entities.DeleteEntity(wall);
            system.Update(0f);
            Assert.That(shuttle.LinearThrust[0], Is.EqualTo(engine.Thrust * 2).Within(0.001));
            Assert.That(shuttle.CenterOfThrust[0].X, Is.EqualTo(1f).Within(0.001));
            Assert.That(examine.GetExamineText(left, left).ToString(), Does.Not.Contain("1/3"));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("SmallThruster", 0f, 0.5f)]
    [TestCase("Thruster", 0f, 0.9f)]
    [TestCase("ThrusterLarge", 0.5f, 1.8f)]
    [TestCase("Thruster3x3", 1f, 2.7f)]
    public async Task LargerThrustersReachFurther(string prototype, float center, float range)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var maps = entities.System<SharedMapSystem>();
            var tiles = new List<(Vector2i, Tile)>();
            for (var x = -2; x <= 4; x++)
            for (var y = -3; y <= 10; y++)
                tiles.Add((new Vector2i(x, y), map.Tile.Tile));
            maps.SetTiles(map.Grid, tiles);
            var source = entities.SpawnEntity(prototype, new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var near = entities.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 0.5f + center, 0.5f + range));
            var far = entities.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 0.5f + center, 2f + range));
            Fire(entities, source);
            Assert.That(entities.GetComponent<DamageableComponent>(near).TotalDamage.Float(), Is.GreaterThan(0));
            Assert.That(entities.GetComponent<DamageableComponent>(far).TotalDamage.Float(), Is.EqualTo(0));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ProtectedFamiliesInheritExhaustImmunityAcrossAllPrototypes()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var factory = entities.ComponentFactory;
            bool DescendsFrom(EntityPrototype prototype, string root)
            {
                return prototypes.EnumerateAllParents<EntityPrototype>(prototype.ID, includeSelf: true)
                    .Any(parent => parent.id == root);
            }
            var checkedCount = 0;
            var windows = 0;
            foreach (var prototype in prototypes.EnumeratePrototypes<EntityPrototype>())
            {
#pragma warning disable RA0002 // Read-only inspection of prototype tags; no live component is modified.
                var window = prototype.TryComp<TagComponent>(out var tags, factory) && tags.Tags.Contains("Window");
#pragma warning restore RA0002
                if (window && prototype.TryComp<DamageableComponent>(out _, factory))
                {
                    Assert.That(prototype.TryComp<ThrusterExhaustImmuneComponent>(out _, factory), Is.False, prototype.ID);
                    windows++;
                    continue;
                }
                var light = prototype.TryComp<PoweredLightComponent>(out _, factory) ||
                    prototype.TryComp<LightBulbComponent>(out _, factory);
                var camera = prototype.TryComp<SurveillanceCameraComponent>(out _, factory) &&
                    prototype.TryComp<DamageableComponent>(out _, factory) &&
                    !prototype.TryComp<MobStateComponent>(out _, factory);
                if (!light && !camera &&
                    !DescendsFrom(prototype, "BaseGreeble") && !DescendsFrom(prototype, "BaseRailing") &&
                    !DescendsFrom(prototype, "GasPassiveVent") &&
                    !DescendsFrom(prototype, "BaseSign") && !DescendsFrom(prototype, "BaseBarSign") &&
                    !DescendsFrom(prototype, "BrbSign") && !DescendsFrom(prototype, "WetFloorSign") &&
                    !DescendsFrom(prototype, "WoodenSign") && !DescendsFrom(prototype, "BitrunMapStructureFluffFokoffSign") &&
                    !DescendsFrom(prototype, "GasPressurePump") && !DescendsFrom(prototype, "GasPressureRegulator"))
                    continue;
                Assert.That(prototype.TryComp<ThrusterExhaustImmuneComponent>(out _, factory), Is.True, prototype.ID);
                checkedCount++;
            }
            Assert.That(checkedCount, Is.GreaterThan(0));
            Assert.That(windows, Is.GreaterThan(0));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MeltingWindowRestoresThrustThroughGrille()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        EntityUid window = default, grille = default, source = default;
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var lattice = new Tile(pair.Server.ResolveDependency<ITileDefinitionManager>()["Lattice"].TileId);
            entities.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(0, 1), lattice);
            var target = new EntityCoordinates(map.Grid, 0.5f, 1.5f);
            grille = entities.SpawnAttachedTo("Grille", target);
            window = entities.SpawnAttachedTo("Window", target);
            source = entities.SpawnAttachedTo("DebugThruster", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            Fire(entities, source);
            Assert.That(entities.GetComponent<ShuttleComponent>(map.Grid).LinearThrust[0],
                Is.EqualTo(entities.GetComponent<ThrusterComponent>(source).Thrust / 3).Within(0.001));
            Assert.That(entities.GetComponent<DamageableComponent>(window).TotalDamage.Float(), Is.GreaterThan(0));
            Fire(entities, source);
        });
        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            Assert.That(entities.Deleted(window), Is.True);
            Assert.That(entities.GetComponent<DamageableComponent>(grille).TotalDamage.Float(), Is.Zero);
            Assert.That(entities.GetComponent<ShuttleComponent>(map.Grid).LinearThrust[0],
                Is.EqualTo(entities.GetComponent<ThrusterComponent>(source).Thrust).Within(0.001));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RestoredShipRetainsProtectionForStockWindowOnly()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var parking = entities.System<ParkingSystem>();
            entities.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(0, 1), map.Tile.Tile);
            entities.SpawnAttachedTo("ReinforcedWindow", new EntityCoordinates(map.Grid, 0.5f, 1.5f));
            parking.RegisterPurchasedShip(map.Grid, Guid.NewGuid(), 1000, "", "Captain");
            var snapshot = parking.FilteredSnapshot(map.Grid);
            entities.DeleteEntity(map.Grid);
            var restored = parking.LoadSnapshot(snapshot);
            entities.System<SharedTransformSystem>().SetCoordinates(restored, new EntityCoordinates(map.MapUid, Vector2.Zero));
            var window = entities.GetComponent<ParkingShuttleComponent>(restored).OriginalItems.Values.Single(uid =>
                entities.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == "ReinforcedWindow");
            var replacement = entities.SpawnAttachedTo("ReinforcedWindow", new EntityCoordinates(restored, 0.5f, 1.5f));
            var source = entities.SpawnAttachedTo("DebugThruster", new EntityCoordinates(restored, 0.5f, 0.5f));
            Fire(entities, source);
            Assert.That(entities.GetComponent<DamageableComponent>(window).TotalDamage.Float(), Is.Zero);
            Assert.That(entities.GetComponent<DamageableComponent>(replacement).TotalDamage.Float(), Is.GreaterThan(0));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ShipyardProtectionOnlyAppliesToInstalledStockHitByOwnExhaust()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            entities.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(0, 1), map.Tile.Tile);
            var target = new EntityCoordinates(map.Grid, 0.5f, 1.5f);
            var window = entities.SpawnAttachedTo("ReinforcedWindow", target);
            var wall = entities.SpawnAttachedTo("WallSolid", target);
            var computer = entities.SpawnAttachedTo("ComputerShuttle", target);
            var cargo = entities.SpawnAttachedTo("CrateGenericSteel", target);
            var crew = entities.SpawnAttachedTo("MobHuman", target);
            entities.System<ParkingSystem>().RegisterPurchasedShip(map.Grid, Guid.NewGuid(), 1000, "", "Captain");
            var source = entities.SpawnEntity("DebugThruster", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var added = entities.SpawnAttachedTo("ReinforcedWindow", target);
            var barrier = entities.SpawnAttachedTo("PlastitaniumWindowIndestructible", target);
            var damage = entities.GetComponent<ThrusterComponent>(source).Damage;
            entities.System<DamageableSystem>().TryChangeDamage(window, damage, origin: source);
            var before = entities.GetComponent<DamageableComponent>(window).TotalDamage.Float();
            Assert.That(before, Is.GreaterThan(0));
            Fire(entities, source);
            Assert.That(entities.GetComponent<DamageableComponent>(window).TotalDamage.Float(), Is.EqualTo(before));
            Assert.That(entities.GetComponent<DamageableComponent>(wall).TotalDamage.Float(), Is.Zero);
            Assert.That(entities.GetComponent<DamageableComponent>(computer).TotalDamage.Float(), Is.Zero);
            Assert.That(entities.GetComponent<DamageableComponent>(added).TotalDamage.Float(), Is.GreaterThan(0));
            Assert.That(entities.GetComponent<DamageableComponent>(cargo).TotalDamage.Float(), Is.GreaterThan(0));
            Assert.That(entities.GetComponent<DamageableComponent>(crew).TotalDamage.Float(), Is.GreaterThan(0));
            Assert.That(entities.Deleted(barrier), Is.False);
            Assert.That(entities.GetComponent<ShuttleComponent>(map.Grid).LinearThrust[0],
                Is.EqualTo(entities.GetComponent<ThrusterComponent>(source).Thrust / 3).Within(0.001));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SupportWallCannotForwardExhaustDamageIntoProtectedDecoration()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        EntityUid source = default, wall = default, antenna = default;
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            entities.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(0, 1), map.Tile.Tile);
            source = entities.SpawnEntity("DebugThruster", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var position = new EntityCoordinates(map.Grid, 0.5f, 1.5f);
            wall = entities.SpawnEntity("WallSolid", position);
            entities.AddComponent<ForwardedExhaustProbeComponent>(wall);
            antenna = entities.SpawnEntity("GreebleAntenna1", position);
        });
        await pair.RunTicksSync(2);
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var probe = entities.System<ForwardedExhaustProbeSystem>();
            probe.Wall = wall;
            probe.Decoration = antenna;
            probe.ForwardedHits = 0;
            try
            {
                Fire(entities, source);
                Assert.That(probe.ForwardedHits, Is.GreaterThan(0));
            }
            finally
            {
                probe.Wall = null;
                probe.Decoration = null;
            }
            Assert.That(entities.GetComponent<DamageableComponent>(antenna).TotalDamage.Float(), Is.Zero);
            Assert.That(entities.GetComponent<DamageableComponent>(wall).TotalDamage.Float(), Is.GreaterThan(0));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ExhaustAlsoDamagesAnotherGridAndDoesNotComeFromGyroscopes()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var maps = entities.System<SharedMapSystem>();
            var otherGrid = maps.CreateGridEntity(map.MapId);
            maps.SetTile(otherGrid, new Vector2i(0, 1), map.Tile.Tile);
            var source = entities.SpawnEntity("DebugThruster", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var wall = entities.SpawnEntity("WallSolid", new EntityCoordinates(otherGrid, 0.5f, 1.5f));
            var window = entities.SpawnAttachedTo("ReinforcedWindow", new EntityCoordinates(otherGrid, 0.5f, 1.5f));
            entities.System<ParkingSystem>().RegisterPurchasedShip(otherGrid, Guid.NewGuid(), 1000, "", "Captain");
            Fire(entities, source);
            Assert.That(entities.GetComponent<DamageableComponent>(window).TotalDamage.Float(), Is.GreaterThan(0));
            Assert.That(entities.GetComponent<ShuttleComponent>(map.Grid).LinearThrust[0],
                Is.EqualTo(entities.GetComponent<ThrusterComponent>(source).Thrust).Within(0.001));
            Assert.That(entities.GetComponent<DamageableComponent>(wall).TotalDamage.Float(), Is.GreaterThan(0));
            entities.System<ThrusterSystem>().DisableLinearThrusters(entities.GetComponent<ShuttleComponent>(map.Grid));
            var gyro = entities.SpawnEntity("DebugGyroscope", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var system = entities.System<ThrusterSystem>();
            system.EnableThruster(gyro, entities.GetComponent<ThrusterComponent>(gyro));
            system.SetAngularThrust(entities.GetComponent<ShuttleComponent>(map.Grid), true);
            var before = entities.GetComponent<DamageableComponent>(wall).TotalDamage;
#pragma warning disable RA0002 // Fixture makes the next exhaust pulse due without changing production cooldowns.
            entities.GetComponent<ThrusterComponent>(gyro).NextFire = TimeSpan.Zero;
#pragma warning restore RA0002
            system.Update(0f);
            Assert.That(entities.GetComponent<DamageableComponent>(wall).TotalDamage, Is.EqualTo(before));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("Plating")]
    [TestCase("FloorSteel")]
    public async Task SubfloorUtilitiesAreSafeWhileExposedMachineryStillBurns(string tile)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        var map = await pair.CreateTestMap(true, tile);
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            entities.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(0, 1), map.Tile.Tile);
            var source = entities.SpawnEntity("DebugThruster", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var targetPosition = new EntityCoordinates(map.Grid, 0.5f, 1.5f);
            var pipe = entities.SpawnEntity("GasPipeStraight", targetPosition);
            var cable = entities.SpawnEntity("CableApcExtension", targetPosition);
            var vent = entities.SpawnEntity("GasVentPump", targetPosition);
            var distantWall = entities.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 0.5f, 2.5f));
            Fire(entities, source);
            Assert.That(entities.GetComponent<DamageableComponent>(pipe).TotalDamage.Float(), Is.Zero);
            Assert.That(entities.GetComponent<DamageableComponent>(cable).TotalDamage.Float(), Is.Zero);
            Assert.That(entities.GetComponent<DamageableComponent>(vent).TotalDamage.Float(), Is.GreaterThan(0));
            Assert.That(entities.GetComponent<DamageableComponent>(distantWall).TotalDamage.Float(), Is.Zero,
                "The shorter plume must not touch the next wall through its fixture skin");
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("/SharedMaps/_Mono/Shuttles/Imported/Expedition/flashpoint.yml")]
    [TestCase("/SharedMaps/_Mono/Shuttles/Imported/Civilian/Devastator.yml")]
    [TestCase("/SharedMaps/_Mono/Shuttles/Imported/Expedition/ilmus.yml")]
    [TestCase("/SharedMaps/_Mono/Shuttles/Imported/Civilian/runo.yml")]
    [TestCase("/SharedMaps/_Mono/Shuttles/baeg.yml")]
    [TestCase("/SharedMaps/_Mono/Shuttles/USSP/sulak.yml")]
    public async Task StockShuttleTakesNoDamageFromAnyOfItsThrusters(string path)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        EntityUid grid = default;
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            entities.System<SharedMapSystem>().CreateMap(out var mapId);
            Assert.That(entities.System<MapLoaderSystem>().TryLoadGrid(mapId,
                new ResPath(path), out var loaded), Is.True);
            grid = loaded!.Value.Owner;
        });
        await pair.RunTicksSync(1);
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var system = entities.System<ThrusterSystem>();
            var engines = new List<EntityUid>();
            entities.System<ParkingSystem>().RegisterPurchasedShip(grid, Guid.NewGuid(), 1000, "", "Captain");
            var before = new Dictionary<EntityUid, float>();
            foreach (var uid in entities.GetEntities().ToArray())
            {
                if (entities.GetComponent<TransformComponent>(uid).GridUid != grid)
                    continue;
                if (entities.TryGetComponent<DamageableComponent>(uid, out var damageable))
                    before[uid] = damageable.TotalDamage.Float();
                if (!entities.TryGetComponent<ThrusterComponent>(uid, out var thruster) ||
                    thruster.Type != ThrusterType.Linear || !thruster.Enabled)
                    continue;
                entities.GetComponent<ApcPowerReceiverComponent>(uid).Powered = true;
                Assert.That(system.CanEnable(uid, thruster), Is.True);
                system.EnableThruster(uid, thruster);
                engines.Add(uid);
            }
            Assert.That(engines, Is.Not.Empty);
            var shuttle = entities.GetComponent<ShuttleComponent>(grid);
            foreach (var direction in new[] { DirectionFlag.South, DirectionFlag.East, DirectionFlag.North, DirectionFlag.West })
                system.EnableLinearThrustDirection(shuttle, direction);
            foreach (var uid in engines)
                Assert.That(entities.GetComponent<ThrusterComponent>(uid).Firing, Is.True);
            for (var pulse = 0; pulse < 5; pulse++)
            {
                foreach (var uid in engines)
#pragma warning disable RA0002 // Fixture advances five exhaust pulses without waiting for real cooldowns.
                    entities.GetComponent<ThrusterComponent>(uid).NextFire = TimeSpan.Zero;
#pragma warning restore RA0002
                system.Update(0f);
            }
            foreach (var (uid, value) in before)
            {
                Assert.That(entities.Deleted(uid), Is.False, $"{path}: entity {uid} was destroyed by exhaust");
                Assert.That(entities.GetComponent<DamageableComponent>(uid).TotalDamage.Float(), Is.EqualTo(value),
                    entities.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID);
            }
            // The purchase record must not cover later construction.
            var source = engines[0];
            var xform = entities.GetComponent<TransformComponent>(source);
            var probe = entities.SpawnEntity("WallSolid", new EntityCoordinates(grid,
                xform.LocalPosition + xform.LocalRotation.RotateVec(Vector2.UnitY)));
            Fire(entities, source);
            Assert.That(entities.GetComponent<DamageableComponent>(probe).TotalDamage.Float(), Is.GreaterThan(0));
        });
        await pair.CleanReturnAsync();
    }

    private static void Fire(IEntityManager entities, EntityUid source)
    {
        var system = entities.System<ThrusterSystem>();
        var component = entities.GetComponent<ThrusterComponent>(source);
        entities.GetComponent<ApcPowerReceiverComponent>(source).Powered = true;
        Assert.That(system.CanEnable(source, component), Is.True, "Floor tiles must not block the exhaust");
        system.EnableThruster(source, component);
        var transform = entities.GetComponent<TransformComponent>(source);
        var direction = (DirectionFlag) (1 << ((int) transform.LocalRotation.GetCardinalDir() / 2));
        system.EnableLinearThrustDirection(entities.GetComponent<ShuttleComponent>(transform.GridUid!.Value), direction);
#pragma warning disable RA0002 // Fixture makes the next exhaust pulse due without changing production cooldowns.
        component.NextFire = TimeSpan.Zero;
#pragma warning restore RA0002
        system.Update(0f);
    }
}
