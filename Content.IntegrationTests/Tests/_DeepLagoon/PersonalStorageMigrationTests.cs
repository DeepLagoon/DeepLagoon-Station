using System;
using System.Linq;
using System.Threading.Tasks;
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class PersonalStorageMigrationTests
{
    [Test]
    public async Task ExistingSavedPrototypesAreNotDeletedByMapMigrations()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false });
        string[] conflicts = [];
        await pair.Server.WaitAssertion(() =>
        {
            var migrations = new BeforeEntityReadEvent();
            pair.Server.EntMan.EventBus.RaiseEvent(EventSource.Local, migrations);
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            conflicts = migrations.DeletedPrototypes.Where(id =>
                    prototypes.TryIndex<EntityPrototype>(id, out var prototype) && !prototype.Abstract &&
                    // Personal storage also explicitly supports mechs marked save:false.
                    (prototype.MapSavable || prototype.Components.ContainsKey("Mech")))
                .OrderBy(id => id).ToArray();
        });
        await pair.CleanReturnAsync();
        Assert.That(conflicts, Is.Empty,
            "Deleting migrations must retire their source prototypes first. Deleting an existing saved prototype " +
            "also deletes its contents during personal-storage withdrawal and invalidates the stored entity count. " +
            "Conflicting prototypes: " + string.Join(", ", conflicts));
    }
}
