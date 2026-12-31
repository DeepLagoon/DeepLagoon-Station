using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared.Database;
using NUnit.Framework;

namespace Content.Tests.Server;

public sealed partial class SectorEconomyTests
{
    private async Task SeedOffers(int count, Func<int, (Guid User, int Profile)> owner)
    {
        await using var db = new SqliteServerDbContext(_options);
        for (var i = 0; i < count; i++)
        {
            var (user, profile) = owner(i);
            var offer = new TradeOffer
            {
                Id = Guid.NewGuid(), User = user, Profile = profile, BuyOrder = i % 2 == 0,
                Currency = i % 3 == 0 ? "goida" : "spessos", Remaining = i % 2 == 0 ? 100 : 1,
                Prototype = "SheetSteel", ItemName = "Steel", Expires = long.MaxValue, Price = 1
            };
            db.LagoonEconomyRecords.Add(new()
            {
                Id = "economy:offer:" + offer.Id.ToString("N"), UserId = user, Data = JsonSerializer.Serialize(offer)
            });
        }
        await db.SaveChangesAsync();
    }

    [TestCase(0, 50)]
    [TestCase(1, 50)]
    [TestCase(2, 100)]
    [TestCase(3, 150)]
    [TestCase(4, 300)]
    public async Task MarketAccountLimitIncludesAllSlotsCurrenciesAndOrders(int productTier, int limit)
    {
        var cycle = (await BeginCycle()).Id;
        var profile = await ProfileId(_user);
        var other = await ProfileId(_user, 1);
        var tier = LagoonEconomyRules.GameTier(productTier);
        if (tier > 0)
        {
            await using var upgrade = new SqliteServerDbContext(_options);
            await EconomyOperations.RememberMarketTier(upgrade, cycle, _user, tier);
        }

        await SeedOffers(limit - 1, i => (_user, i % 2 == 0 ? other : profile));
        var request = new TradeCreate(Guid.NewGuid(), _user, profile, true, "SheetSteel", "Steel", "", 5, 10, new(), null, null) { Cycle = cycle };
        await CreateCycleOffer(request);
        await using var db = new SqliteServerDbContext(_options);
        var board = await EconomyOperations.Board(db, _user, other);
        Assert.That((board.ActiveOffers, board.OfferLimit), Is.EqualTo((limit, limit)));
        Assert.That((await EconomyOperations.CreateOffer(db, request, 1)).Applied, Is.False);
        var error = Assert.ThrowsAsync<TradeOfferLimitException>(() =>
            BasketLot((_user, other), cycle, 100, 1))!;
        Assert.That((error.Message, error.Active, error.Limit), Is.EqualTo(("account_offer_limit", limit, limit)));
        await EconomyOperations.CancelOffer(db, _user, profile, request.Operation, Guid.NewGuid(), 2);
        Assert.That((await EconomyOperations.Board(db, _user, profile)).ActiveOffers, Is.EqualTo(limit - 1));
        await BasketLot((_user, other), cycle, 100, 1);
        Assert.That((await EconomyOperations.Board(db, _user, profile)).ActiveOffers, Is.EqualTo(limit));
    }

    [Test]
    public async Task MarketTierSurvivesReopeningOnlyUntilNextCycle()
    {
        var cycle = (await BeginCycle()).Id;
        var profile = await ProfileId(_user);
        var other = await BasketTrader();
        foreach (var tier in new[] { 1, 3, 2 })
        {
            await using var upgrade = new SqliteServerDbContext(_options);
            await EconomyOperations.RememberMarketTier(upgrade, cycle, _user, tier);
        }
        Assert.That((await BeginCycle()).Id, Is.EqualTo(cycle));
        await using var db = new SqliteServerDbContext(_options);
        Assert.That((await EconomyOperations.Board(db, _user, profile)).OfferLimit, Is.EqualTo(300));
        Assert.That((await EconomyOperations.Board(db, other.User, other.Profile)).OfferLimit, Is.EqualTo(50));
        await CloseCycle(cycle);
        Assert.That((await BeginCycle()).Id, Is.Not.EqualTo(cycle));
        Assert.That(Assert.ThrowsAsync<InvalidOperationException>(() =>
            EconomyOperations.RememberMarketTier(db, cycle, _user, 3))!.Message, Is.EqualTo("round_closed"));
        Assert.That((await EconomyOperations.Board(db, _user, profile)).OfferLimit, Is.EqualTo(50));
    }

    [Test]
    public async Task MarketServerLimitIsAlsoTheBoardSizeAndDoesNotReserveMoneyOnFailure()
    {
        var cycle = (await BeginCycle()).Id;
        var profile = await ProfileId(_user);
        var others = Enumerable.Range(0, 160).Select(_ => Guid.NewGuid()).ToArray();
        await SeedOffers(7999, i => (others[i % others.Length], i + 1));
        await BasketLot((_user, profile), cycle, 25, 1);
        await using var db = new SqliteServerDbContext(_options);
        var board = await EconomyOperations.Board(db, _user, profile);
        Assert.That(board.Offers, Has.Length.EqualTo(8000));
        Assert.That(board.ActiveOffers, Is.EqualTo(1));
        var request = new TradeCreate(Guid.NewGuid(), _user, profile, true, "SheetSteel", "Steel", "", 1, 500, new(), null, null) { Cycle = cycle };
        var error = Assert.ThrowsAsync<TradeOfferLimitException>(() => CreateCycleOffer(request))!;
        Assert.That((error.Message, error.Active, error.Limit), Is.EqualTo(("server_offer_limit", 1, 50)));
        Assert.That((await EconomyOperations.Read(db, _user, 0)).Bank, Is.EqualTo(board.Bank));
    }

    [Test]
    public async Task MarketRoundEndSettlesListingsAcrossBatchesAndResetsAccountLimit()
    {
        var cycle = (await BeginCycle()).Id;
        var profile = await ProfileId(_user);
        await using (var upgrade = new SqliteServerDbContext(_options))
            await EconomyOperations.RememberMarketTier(upgrade, cycle, _user, 3);
        for (var i = 0; i < 21; i++)
            await CreateCycleOffer(new(Guid.NewGuid(), _user, profile, true, "Steel", "Steel", "", 1, 10, new(), null, null) { Cycle = cycle });

        await CloseCycle(cycle);
        await ExpireCycle();
        var pending = await BeginCycle();
        Assert.That(pending.Closed && pending.PendingSettlement, Is.True);
        await using (var db = new SqliteServerDbContext(_options))
            Assert.That((await EconomyOperations.Read(db, _user, 0)).Bank, Is.EqualTo(799990));
        await ExpireCycle();
        Assert.That((await BeginCycle()).Id, Is.Not.EqualTo(cycle));
        await using var reopened = new SqliteServerDbContext(_options);
        var board = await EconomyOperations.Board(reopened, _user, profile);
        Assert.That((board.Bank, board.ActiveOffers, board.OfferLimit), Is.EqualTo((800000L, 0, 50)));
    }

    [Test]
    public void ShopShowsMarketLimitsInProductOrder()
    {
        var rows = JsonSerializer.SerializeToElement(LagoonShopCatalog.Benefits(new LagoonEconomyState(), DateTime.UtcNow))
            .GetProperty("rows").EnumerateArray();
        var row = rows.Single(r => r.GetProperty("title").GetString()!.Contains("активные объявления"));
        Assert.That(new[] { "free", "spark", "impulse", "shine", "nova" }.Select(k => row.GetProperty(k).GetString()),
            Is.EqualTo(new[] { "50", "50", "100", "150", "300" }));
        Assert.That(LagoonEconomyRules.MarketOfferLimit(LagoonEconomyRules.GameTier(
            LagoonEconomyRules.ProductTier(0, false, discordBooster: true))), Is.EqualTo(100));
    }
}
