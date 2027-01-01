using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Traits.Components;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantClipperValidationTests
{
    [Test]
    public async Task SampledMarkerVetoesRealClippersBeforeDamageOrPacket()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var user = e.SpawnEntity("MobHuman", map.GridCoords);
            var clippers = e.SpawnEntity("HydroponicsToolClippers", map.GridCoords);
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("TomatoPlants", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            var holder = e.GetComponent<PlantHolderComponent>(plant);
            holder.Age = 20;
            var health = holder.Health;
            var startingPackets = e.EntityQuery<SeedComponent>().Count();

            void Clip()
            {
                var interaction = new AfterInteractEvent(user, clippers, plant, map.GridCoords, true);
                e.EventBus.RaiseLocalEvent(clippers, interaction);
                Assert.That(interaction.Handled, Is.True);
            }

            // Mark after growth, exactly as with a previous successful clipping.
            // Cancellation must work independently of the order the components were added.
            e.EnsureComponent<PlantTraitSampledComponent>(plant);
            Clip();
            Assert.That(holder.Health, Is.EqualTo(health));
            Assert.That(e.EntityQuery<SeedComponent>().Count(), Is.EqualTo(startingPackets));
            e.RemoveComponent<PlantTraitSampledComponent>(plant);
            Clip();
            Assert.That(holder.Health, Is.LessThan(health));
            Assert.That(e.EntityQuery<SeedComponent>().Count(), Is.EqualTo(startingPackets + 1));
        });
        await pair.CleanReturnAsync();
    }
}
