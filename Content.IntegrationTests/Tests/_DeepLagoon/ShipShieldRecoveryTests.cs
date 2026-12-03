using System.IO;
using System.Linq;
using Content.Server._Crescent.ShipShields;
using Content.Server._Crescent.ShipShields.Components;
using Content.Server.Power.Components;
using Content.Shared._Crescent.ShipShields;
using Robust.Shared.Audio.Components;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ShipShieldRecoveryTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task SavedActiveShieldIsRecreatedOnceWhenPowerReturns(bool initiallyUnpowered)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        EntityUid restoredGrid = default, restoredEmitter = default, savedShield = default, activeShield = default;

        await pair.Server.WaitAssertion(() =>
        {
            var generator = entities.SpawnEntity("ShieldGenerator", map.GridCoords);
            var power = entities.GetComponent<ApcPowerReceiverComponent>(generator);
            power.NeedsPower = false;
            power.Powered = true;
            var system = entities.System<ShipShieldsSystem>();
            system.Update(1.5f);
            Assert.That(entities.GetComponent<ShipShieldEmitterComponent>(generator).Shield, Is.Not.Null);

            var loader = entities.System<MapLoaderSystem>();
            using var writer = new StringWriter();
            Assert.That(loader.TrySaveGrid(map.Grid, writer), Is.True);
            using var reader = new StringReader(writer.ToString());
            Assert.That(loader.TryLoadGeneric(reader, "saved-active-ship-shield", out var loaded,
                new MapLoadOptions { DeserializationOptions = new() { InitializeMaps = true, LogOrphanedGrids = false } }), Is.True);
            restoredGrid = loaded.Grids.Single().Owner;
            restoredEmitter = loaded.Entities.Single(uid => entities.HasComponent<ShipShieldEmitterComponent>(uid));
            savedShield = loaded.Entities.Single(uid => entities.HasComponent<ShipShieldComponent>(uid));

            var restoredPower = entities.GetComponent<ApcPowerReceiverComponent>(restoredEmitter);
            restoredPower.NeedsPower = false;
            restoredPower.Powered = !initiallyUnpowered;
            var soundsBefore = PowerUpSounds();
            system.Update(1.5f);
            var emitter = entities.GetComponent<ShipShieldEmitterComponent>(restoredEmitter);
            if (initiallyUnpowered)
            {
                // Discard both halves of the saved, unlinked shield even without power.
                Assert.That(entities.HasComponent<ShipShieldedComponent>(restoredGrid), Is.False);
                Assert.That(emitter.Shield, Is.Null);
                Assert.That(PowerUpSounds(), Is.EqualTo(soundsBefore));
                restoredPower.Powered = true;
                system.Update(1.5f);
            }

            Assert.That(emitter.Shield, Is.Not.Null);
            activeShield = emitter.Shield.Value;
            Assert.That(activeShield, Is.Not.EqualTo(savedShield));
            Assert.That(emitter.Shielded, Is.EqualTo(restoredGrid));
            Assert.That(entities.GetComponent<ShipShieldedComponent>(restoredGrid).Shield, Is.EqualTo(activeShield));
            var shield = entities.GetComponent<ShipShieldComponent>(activeShield);
            Assert.That(shield.Source, Is.EqualTo(restoredEmitter));
            Assert.That(shield.Shielded, Is.EqualTo(restoredGrid));
            Assert.That(entities.GetComponent<FixturesComponent>(activeShield).Fixtures.Keys,
                Is.EquivalentTo(new[] { "shield", "internalShield" }));
            Assert.That(PowerUpSounds(), Is.EqualTo(soundsBefore + 1));

            for (var i = 0; i < 5; i++)
                system.Update(1.5f);
            Assert.That(emitter.Shield, Is.EqualTo(activeShield));
            Assert.That(PowerUpSounds(), Is.EqualTo(soundsBefore + 1), "An already restored shield must not replay its startup sound.");
        });

        await pair.RunTicksSync(2);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(savedShield), Is.False, "The saved collider must not remain beside the restored shield.");
            Assert.That(entities.EntityQuery<ShipShieldComponent, TransformComponent>()
                .Count(pair => pair.Item2.GridUid == restoredGrid), Is.EqualTo(1));

            // An unexpectedly deleted runtime shield must also be recoverable.
            entities.DeleteEntity(activeShield);
            entities.System<ShipShieldsSystem>().Update(1.5f);
            var replacement = entities.GetComponent<ShipShieldEmitterComponent>(restoredEmitter).Shield;
            Assert.That(replacement, Is.Not.Null.And.Not.EqualTo(activeShield));
            Assert.That(entities.EntityExists(replacement.Value), Is.True);
        });
        await pair.CleanReturnAsync();

        int PowerUpSounds() => entities.EntityQuery<AudioComponent>()
            .Count(audio => audio.FileName == "/Audio/Effects/teleport_arrival.ogg");
    }

    [Test]
    public async Task IncrementalLoadDefersShieldRecoveryUntilTheGridIsUnpaused()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        var maps = entities.System<SharedMapSystem>();
        MapLoaderSystem.IncrementalGridLoad job = null;
        MapId stagingId = default;
        EntityUid savedShield = default, generator = default, grid = default;
        await pair.Server.WaitAssertion(() =>
        {
            var source = entities.SpawnEntity("ShieldGenerator", map.GridCoords);
            var power = entities.GetComponent<ApcPowerReceiverComponent>(source);
            power.NeedsPower = false;
            power.Powered = true;
            entities.System<ShipShieldsSystem>().Update(1.5f);
            var loader = entities.System<MapLoaderSystem>();
            using var writer = new StringWriter();
            Assert.That(loader.TrySaveGrid(map.Grid, writer), Is.True);
            var snapshot = writer.ToString();
            maps.CreateMap(out stagingId, runMapInit: false);
            job = loader.BeginIncrementalGridLoad(stagingId, () => new StringReader(snapshot), allowPostMapInit: true);
        });

        for (var i = 0; i < 1000 && !job.Completed; i++)
        {
            await pair.Server.WaitAssertion(() => job.MoveNext());
            await pair.Server.WaitRunTicks(1);
        }

        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(job.Completed && job.Grid.HasValue, Is.True);
            grid = job.Grid.Value.Owner;
            savedShield = job.Entities.Single(uid => entities.HasComponent<ShipShieldComponent>(uid));
            generator = job.Entities.Single(uid => entities.HasComponent<ShipShieldEmitterComponent>(uid));
            Assert.That(entities.EntityExists(savedShield), Is.True, "Recovery must not delete entities during incremental startup.");
            var power = entities.GetComponent<ApcPowerReceiverComponent>(generator);
            power.NeedsPower = false;
            power.Powered = true;
            maps.SetPaused(stagingId, false);
            entities.System<ShipShieldsSystem>().Update(1.5f);
            var emitter = entities.GetComponent<ShipShieldEmitterComponent>(generator);
            Assert.That(emitter.Shield, Is.Not.Null.And.Not.EqualTo(savedShield));
            Assert.That(entities.GetComponent<ShipShieldedComponent>(grid).Shield, Is.EqualTo(emitter.Shield));
            job.Dispose();
        });
        await pair.RunTicksSync(2);
        await pair.Server.WaitAssertion(() => Assert.That(entities.EntityExists(savedShield), Is.False));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DisabledGridDoesNotCreateShieldsOrReplaySounds()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var generator = entities.SpawnEntity("ShieldGenerator", map.GridCoords);
            var power = entities.GetComponent<ApcPowerReceiverComponent>(generator);
            power.NeedsPower = false;
            power.Powered = true;
            entities.AddComponent<ShipShieldDisabledGridComponent>(map.Grid);
            var soundsBefore = entities.EntityQuery<AudioComponent>().Count();
            for (var i = 0; i < 5; i++)
                entities.System<ShipShieldsSystem>().Update(1.5f);
            Assert.That(entities.GetComponent<ShipShieldEmitterComponent>(generator).Shield, Is.Null);
            Assert.That(entities.HasComponent<ShipShieldedComponent>(map.Grid), Is.False);
            Assert.That(entities.EntityQuery<AudioComponent>().Count(), Is.EqualTo(soundsBefore));
        });
        await pair.CleanReturnAsync();
    }
}
