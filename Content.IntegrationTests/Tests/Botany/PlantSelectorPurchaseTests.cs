using System.Linq;
using System.Numerics;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorPurchaseTests
{
    // Proves a missing actual payment reader cannot produce an accepted purchase preparation.
    // Does not provide a test or game balance.
    private sealed class MissingPayment : ISelectorPurchasePayment
    {
        public int Reads;
        public bool TryGetAvailable(EntityUid source, out BigInteger available)
        {
            Reads++;
            available = BigInteger.Zero;
            return false;
        }
    }

    [Test]
    public async Task FreshPacketIsReadOnlyAndStaleOrRawSnapshotIsRejected()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var system = e.System<PlantSelectorPurchaseSystem>();
            var botany = e.System<BotanySystem>();
            var packet = e.SpawnEntity("AloeSeeds", map.GridCoords);
            var device = e.SpawnEntity("PlantAnalyzer", map.GridCoords);
            var seed = e.GetComponent<SeedComponent>(packet);
            Assert.That(seed.PlantData, Is.Null);
            Assert.That(system.TryReadView(packet, out var view, out _), Is.True);
            Assert.That(view!.Owned, Is.EquivalentTo(new[] { "root" }));
            Assert.That(seed.PlantData, Is.Null);

            var edge = view.Map.Edges.First(x => x.From == "root" || x.To == "root");
            var adjacent = edge.From == "root" ? edge.To : edge.From;
            var request = new SelectorPurchaseRequest(view.Identity, new[] { adjacent }, null);
            var payment = new MissingPayment();
            var old = request with { Expected = request.Expected with { RoundSeed = "old-round" } };
            Assert.That(system.PrepareCommit(packet, device, old, payment).Error,
                Is.EqualTo(SelectorPrepareError.StaleRound));
            Assert.That(payment.Reads, Is.Zero);

            var missing = system.PrepareCommit(packet, device, request, payment);
            Assert.That(missing.Error, Is.EqualTo(SelectorPrepareError.PaymentUnavailable));
            Assert.That(missing.Ready, Is.False);
            Assert.That(seed.PlantData, Is.Null);
            Assert.That(payment.Reads, Is.EqualTo(1));

            var editable = botany.EnsureEditableSeedSnapshot((packet, seed))!.Value;
            Assert.That(system.TryReadView(editable, out _, out _), Is.False);
            Assert.That(system.TryReadView(packet, out var changed, out _), Is.True);
            Assert.That(changed!.Identity.Revision, Is.Not.EqualTo(view.Identity.Revision));
            Assert.That(system.PrepareCommit(packet, device, request, payment).Error,
                Is.EqualTo(SelectorPrepareError.StaleRevision));
            Assert.That(payment.Reads, Is.EqualTo(1));
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(editable), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LivingPlantRequiresItsRealTrayAndPositiveHealth()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var system = e.System<PlantSelectorPurchaseSystem>();
            var specimen = e.SpawnEntity("AloePlants", map.GridCoords);
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            Assert.That(system.TryReadView(specimen, out _, out _), Is.False);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, specimen);
            Assert.That(system.TryReadView(specimen, out var view, out _), Is.True);
            Assert.That(view!.Identity.SpeciesId, Is.EqualTo("AloePlants"));
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(specimen), Is.False);
            e.GetComponent<PlantHolderComponent>(specimen).Health = 0;
            Assert.That(system.TryReadView(specimen, out _, out _), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
