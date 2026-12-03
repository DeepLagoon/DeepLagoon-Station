using System.Threading.Tasks;
using Content.Server.Salvage;
using Content.Server.Shuttles.Systems;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture]
public sealed class PlanetLandingCooldownTests
{
    [TestCase(FTLState.Starting)]
    [TestCase(FTLState.Travelling)]
    [TestCase(FTLState.Arriving)]
    [TestCase(FTLState.Cooldown)]
    public async Task OnlyPlanetLandingCanIgnoreCompletedFlightCooldown(FTLState state)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Destructive = true });
        var world = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var salvage = entities.System<SalvageSystem>();
            var shuttle = entities.System<ShuttleSystem>();
            entities.AddComponent<FTLComponent>(world.Grid).State = state;
            Assert.That(shuttle.CanFTL(world.Grid, out _), Is.False, "Ordinary FTL must still enforce cooldown.");
            Assert.That(shuttle.CanFTL(world.Grid, out _, ignoreCooldown: true), Is.EqualTo(state == FTLState.Cooldown));
            Assert.That(salvage.IsExpeditionFtlBusy(world.Grid), Is.EqualTo(state != FTLState.Cooldown));
            salvage.ClearPlanetLandingCooldown(world.Grid);
            Assert.That(entities.HasComponent<FTLComponent>(world.Grid), Is.EqualTo(state != FTLState.Cooldown),
                "A landing request must never remove an active departure, travel or arrival.");
        });
        await pair.CleanReturnAsync();
    }
}
