using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.SpaceChunks;
using Content.Shared._DeepLagoon.SpaceEnvironment;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

public sealed partial class SpaceChunkPersistenceTests
{
    [Test]
    public async Task DetachedSnapshotsKeepTheirBackupsUntilStopAndLeaveOtherFilesAlone()
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var first = await pair.CreateTestMap();
        var second = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        var sectors = em.System<SpaceChunkSystem>();
        await pair.Server.WaitAssertion(() =>
        {
            em.EnsureComponent<SpaceEnvironmentComponent>(first.MapUid);
            em.EnsureComponent<SpaceEnvironmentComponent>(second.MapUid);
            ExpireIdle(em);
        });
        await Pump(pair, () => !em.EntityExists(first.Grid) && !em.EntityExists(second.Grid)
            && sectors.SleepingRegions == 2);

        var snapshots = Directory.GetFiles(disk.Path, "*.yml", SearchOption.AllDirectories);
        Assert.That(snapshots, Has.Length.EqualTo(2));
        var unrelated = Path.Combine(Path.GetDirectoryName(snapshots[0])!, $"{Guid.NewGuid():N}.yml");
        File.WriteAllText(unrelated, "unrelated");
        var expected = snapshots.SelectMany(file => new[] { file, file + ".bak", file + ".json" }).ToArray();
        await pair.Server.WaitAssertion(() =>
        {
            em.DeleteEntity(first.MapUid);
            em.DeleteEntity(second.MapUid);
        });
        await Pump(pair, () => sectors.DetachedSnapshotFiles == 2 && sectors.SleepingRegions == 0);
        Assert.That(expected.All(File.Exists), Is.True);

        await pair.Server.WaitAssertion(() =>
        {
            typeof(SpaceChunkSystem).GetMethod("Stop", Private)!.Invoke(sectors, null);
            Assert.That(sectors.DetachedSnapshotFiles, Is.Zero);
        });
        await Pump(pair, () => !expected.Any(File.Exists));
        Assert.That(File.ReadAllText(unrelated), Is.EqualTo("unrelated"));
    }

    [Test]
    public async Task DeletedWorldReleasesOnlyItsSleepingRegionsAndRequests()
    {
        await using var pair = await StartHarness();
        await using var disk = await UseDisk(pair);
        var removed = await pair.CreateTestMap();
        var survivor = await pair.CreateTestMap();
        var em = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            em.EnsureComponent<SpaceEnvironmentComponent>(removed.MapUid);
            em.EnsureComponent<SpaceEnvironmentComponent>(survivor.MapUid);
            ExpireIdle(em);
        });
        await Pump(pair, () => !em.EntityExists(removed.Grid) && !em.EntityExists(survivor.Grid)
            && em.System<SpaceChunkSystem>().SleepingRegions == 2);

        string file = null;
        Guid id = default;
        await pair.Server.WaitAssertion(() =>
        {
            var sectors = em.System<SpaceChunkSystem>();
            var cold = (IDictionary)typeof(SpaceChunkSystem).GetField("_cold", Private)!.GetValue(sectors)!;
            var region = cold.Values.Cast<object>().Single(r =>
                (EntityUid)r.GetType().GetField("Map")!.GetValue(r)! == removed.MapUid);
            file = (string)region.GetType().GetField("File")!.GetValue(region)!;
            id = (Guid)region.GetType().GetField("Id")!.GetValue(region)!;
            Assert.That(sectors.PrepareArrival(new EntityCoordinates(removed.MapUid, Vector2.Zero), 64), Is.False);
            em.DeleteEntity(removed.MapUid);
        });

        await pair.RunTicksSync(10);
        await pair.Server.WaitAssertion(() =>
        {
            var sectors = em.System<SpaceChunkSystem>();
            var requests = (IDictionary)typeof(SpaceChunkSystem).GetField("_requested", Private)!.GetValue(sectors)!;
            Assert.That(sectors.SleepingRegions, Is.EqualTo(1));
            Assert.That(requests.Contains(id), Is.False);
            Assert.That(File.Exists(file), Is.True, "Keep the original file until the normal end-of-round cleanup.");
            Assert.That(sectors.PrepareArrival(new EntityCoordinates(survivor.MapUid, Vector2.Zero), 64), Is.False);
        });
        await Pump(pair, () => em.System<SpaceChunkSystem>().SleepingRegions == 0);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(em.EntityExists(survivor.MapUid), Is.True);
            Assert.That(em.EntityExists(removed.MapUid), Is.False);
            Assert.That(File.Exists(file), Is.True);
        });
    }
}
