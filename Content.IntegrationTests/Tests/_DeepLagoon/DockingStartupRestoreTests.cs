using System.Reflection;
using System.Threading.Tasks;
using Content.Server.Shuttles.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class DockingStartupRestoreTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task MissingExternalDockDoesNotAbortRestoredEntityStartup(bool targetExists)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var dock = entities.CreateEntityUninitialized("AirlockShuttle", map.GridCoords);
            var component = entities.GetComponent<DockingComponent>(dock);
            component.DockedWith = targetExists ? entities.SpawnEntity(null, map.GridCoords) : EntityUid.Invalid;
            component.DockJointId = "missing-external-dock";
            // Recreate an anchored serialized transform before component initialization.
            typeof(TransformComponent).GetField("_anchored", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(entities.GetComponent<TransformComponent>(dock), true);

            entities.InitializeAndStartEntity(dock);

            Assert.That(component.DockedWith, Is.Null);
            Assert.That(component.DockJointId, Is.Null);
            Assert.That(entities.GetComponent<MetaDataComponent>(dock).EntityLifeStage, Is.EqualTo(EntityLifeStage.MapInitialized));
            entities.DeleteEntity(map.MapUid);
        });
        await pair.CleanReturnAsync();
    }
}
