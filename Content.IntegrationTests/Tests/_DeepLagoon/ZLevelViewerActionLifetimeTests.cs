using Robust.Shared.Enums;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ZLevelViewerActionLifetimeTests
{
    [Test]
    public async Task ReattachingToSameBodyReleasesPreviousLookUpAction()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var session = await server.AddDummySession();
        await PoolManager.WaitUntil(server, () => session.Status == SessionStatus.InGame);
        var entities = server.EntMan;
        EntityUid body = default;
        var baseline = 0;

        int CountLookUpActions()
        {
            var count = 0;
            var query = entities.AllEntityQueryEnumerator<MetaDataComponent>();
            while (query.MoveNext(out _, out var meta))
            {
                if (meta.EntityPrototype?.ID == "CEActionToggleLookUp")
                    count++;
            }

            return count;
        }

        await server.WaitAssertion(() =>
        {
            body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            baseline = CountLookUpActions();
        });

        for (var i = 0; i < 3; i++)
        {
            await server.WaitAssertion(() =>
            {
                Assert.That(server.PlayerMan.SetAttachedEntity(session, body), Is.True);
                Assert.That(CountLookUpActions(), Is.EqualTo(baseline + 1));
                server.PlayerMan.SetAttachedEntity(session, null);
            });

            // SharedActionsSystem queues deletion at the end of the tick.
            await pair.RunTicksSync(2);
            await server.WaitAssertion(() =>
            {
                Assert.That(entities.EntityExists(body), Is.True);
                Assert.That(CountLookUpActions(), Is.EqualTo(baseline));
            });
        }

        await server.RemoveDummySession(session);
        await pair.CleanReturnAsync();
    }
}
