using System.Linq;
using Content.Server._DeepLagoon.ShuttleParking;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Access.Components;
using Content.Shared.Shuttles.Components;
using Moq;
using Robust.Shared.Console;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Network;

namespace Content.IntegrationTests.Tests._DeepLagoon;

// Test fixtures populate the same restricted deed fields as ShipyardSystem.
#pragma warning disable RA0002
[TestFixture, NonParallelizable]
public sealed class ShuttleDeedBindingTests
{
    [Test]
    public async Task BindingRemovesActivePausedAndIndirectAccessAndPreservesOwnershipAndRestrictions()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var ship = map.Grid.Owner;
            em.EnsureComponent<ShuttleComponent>(ship);
            var card = em.SpawnEntity("PDVRakhshanIDCard", map.GridCoords);
            em.GetComponent<IdCardComponent>(card).FullName = "Аманда Лии";
            var oldCard = em.SpawnEntity("PassengerIDCard", map.GridCoords);
            var pausedCard = em.SpawnEntity("PassengerIDCard", map.GridCoords);
            em.System<MetaDataSystem>().SetEntityPaused(pausedCard, true);
            var indirect = em.SpawnEntity(null, map.GridCoords);
            var otherShip = em.System<SharedMapSystem>().CreateGridEntity(map.MapId).Owner;
            var otherCard = em.SpawnEntity("PassengerIDCard", map.GridCoords);
            var unrelated = em.AddComponent<ShuttleDeedComponent>(otherCard);
            unrelated.ShuttleUid = otherShip;
            unrelated.DeedHolder = otherCard;

            var gridDeed = em.AddComponent<ShuttleDeedComponent>(ship);
            gridDeed.ShuttleUid = ship;
            gridDeed.ShuttleName = "Test vessel";
            gridDeed.ShuttleNameSuffix = "1234-DL";
            gridDeed.ShuttleOwner = "Old captain";
            gridDeed.DeedHolder = oldCard;
            gridDeed.PurchasedWithVoucher = true;
            gridDeed.PurchaseVoucherUid = "voucher-history";
            foreach (var uid in new[] { oldCard, pausedCard, indirect })
            {
                var deed = em.AddComponent<ShuttleDeedComponent>(uid);
                deed.ShuttleUid = ship;
                deed.DeedHolder = pausedCard;
            }
            var ownership = em.AddComponent<ShipOwnershipComponent>(ship);
            var account = new NetUserId(Guid.NewGuid());
            ownership.OwnerUserId = account;
            var parking = em.AddComponent<ParkingShuttleComponent>(ship);
            parking.OwnerAccount = account.UserId;
            parking.OwnerName = "Original parking owner";
            var identity = parking.Identity = Guid.NewGuid();

            var console = em.SpawnEntity("ComputerShuttle", map.GridCoords);
            var lockSystem = em.System<ShuttleConsoleLockSystem>();
            var consoleLock = em.EnsureComponent<ShuttleConsoleLockComponent>(console);
            lockSystem.SetShuttleId(console, ship.ToString(), consoleLock);
            var host = pair.Server.ResolveDependency<IConsoleHost>();
            var command = host.AvailableCommands["dlbindshuttle"];
            var shell = new Mock<IConsoleShell>();
            command.Execute(shell.Object, "", [$"n{em.GetNetEntity(card)}", em.GetNetEntity(ship).ToString()]);
            shell.Verify(s => s.WriteError(It.IsAny<string>()), Times.Never);
            shell.Verify(s => s.WriteLine(It.Is<string>(text => text.Contains("ГОТОВО") && text.EndsWith("2."))), Times.Once);

            var bound = em.GetComponent<ShuttleDeedComponent>(card);
            Assert.Multiple(() =>
            {
                Assert.That(bound.ShuttleUid, Is.EqualTo(ship));
                Assert.That(bound.DeedHolder, Is.EqualTo(card));
                Assert.That(bound.ShuttleName, Is.EqualTo("Test vessel"));
                Assert.That(bound.ShuttleNameSuffix, Is.EqualTo("1234-DL"));
                Assert.That(bound.ShuttleOwner, Is.EqualTo("Аманда Лии"));
                Assert.That(bound.PurchasedWithVoucher, Is.True);
                Assert.That(bound.PurchaseVoucherUid, Is.EqualTo("voucher-history"));
                Assert.That(em.HasComponent<ShuttleDeedComponent>(oldCard), Is.False);
                Assert.That(em.HasComponent<ShuttleDeedComponent>(pausedCard), Is.False);
                Assert.That(gridDeed.DeedHolder, Is.EqualTo(card));
                Assert.That(em.GetComponent<ShuttleDeedComponent>(indirect).DeedHolder, Is.EqualTo(card));
                Assert.That(unrelated.ShuttleUid, Is.EqualTo(otherShip));
                Assert.That(unrelated.DeedHolder, Is.EqualTo(otherCard));
                Assert.That(ownership.OwnerUserId, Is.EqualTo(account));
                Assert.That(parking.OwnerAccount, Is.EqualTo(account.UserId));
                Assert.That(parking.OwnerName, Is.EqualTo("Original parking owner"));
                Assert.That(parking.Identity, Is.EqualTo(identity));
                Assert.That(em.GetComponent<ShipGridLockComponent>(ship).Locked, Is.True);
            });

            Assert.That(lockSystem.TryUnlock(console, oldCard, consoleLock), Is.False);
            Assert.That(lockSystem.TryUnlock(console, pausedCard, consoleLock), Is.False);
            Assert.That(lockSystem.TryUnlock(console, card, consoleLock), Is.True);
            Assert.That(em.System<ShipyardSystem>().TryRebindShuttleDeed(card, ship, out var removed, out var error), Is.True, error);
            Assert.That(removed, Is.Zero, "Repeating the command must keep the selected card bound.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task InvalidArgumentsAndTargetsLeaveExistingDeedsIntact()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var card = em.SpawnEntity("PassengerIDCard", map.GridCoords);
            var oldDeed = em.AddComponent<ShuttleDeedComponent>(card);
            oldDeed.ShuttleUid = map.Grid.Owner;
            oldDeed.ShuttleName = "Existing deed";
            var notCard = em.SpawnEntity("Paper", map.GridCoords);
            var deleted = em.SpawnEntity(null, map.GridCoords);
            var deletedId = em.GetNetEntity(deleted).ToString();
            em.DeleteEntity(deleted);
            em.EnsureComponent<ShuttleComponent>(map.Grid.Owner);
            var command = pair.Server.ResolveDependency<IConsoleHost>().AvailableCommands["dlbindshuttle"];
            var cardId = em.GetNetEntity(card).ToString();
            var shipId = em.GetNetEntity(map.Grid.Owner).ToString();
            string[][] cases =
            [
                [], [cardId], [cardId, shipId, "extra"], ["bad", shipId], ["-1", shipId],
                [cardId, "bad"], [deletedId, shipId], [cardId, deletedId],
                [em.GetNetEntity(notCard).ToString(), shipId], [cardId, cardId], [cardId, shipId],
            ];
            foreach (var args in cases)
            {
                var shell = new Mock<IConsoleShell>();
                command.Execute(shell.Object, string.Join(' ', args), args);
                shell.Verify(s => s.WriteError(It.IsAny<string>()), Times.Once);
                Assert.That(em.GetComponent<ShuttleDeedComponent>(card), Is.SameAs(oldDeed));
                Assert.That(oldDeed.ShuttleUid, Is.EqualTo(map.Grid.Owner));
                Assert.That(oldDeed.ShuttleName, Is.EqualTo("Existing deed"));
                Assert.That(em.HasComponent<ShuttleDeedComponent>(map.Grid.Owner), Is.False);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CompletionShowsNamedCardsAndShuttleGridsWithOptionalNetIdPrefix()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false, InLobby = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var em = pair.Server.EntMan;
            var card = em.SpawnEntity("PassengerIDCard", map.GridCoords);
            em.System<MetaDataSystem>().SetEntityName(card, "Карта Аманды Лии");
            em.System<MetaDataSystem>().SetEntityPaused(card, true);
            var ship = map.Grid.Owner;
            em.EnsureComponent<ShuttleComponent>(ship);
            em.System<MetaDataSystem>().SetEntityName(ship, "Шаттл Аманды");
            var command = pair.Server.ResolveDependency<IConsoleHost>().AvailableCommands["dlbindshuttle"];
            var shell = Mock.Of<IConsoleShell>();
            var cardId = em.GetNetEntity(card).ToString();
            var shipId = em.GetNetEntity(ship).ToString();

            var cards = command.GetCompletion(shell, [cardId]);
            Assert.That(cards.Hint, Does.Contain("ID-карты"));
            Assert.That(cards.Options.Any(o => o.Value == cardId && o.Hint == "Карта Аманды Лии"), Is.True);
            Assert.That(command.GetCompletion(shell, [$"n{cardId}"]).Options.Any(o => o.Value == $"n{cardId}"), Is.True);
            var ships = command.GetCompletion(shell, [cardId, shipId]);
            Assert.That(ships.Hint, Does.Contain("шаттла"));
            Assert.That(ships.Options.Any(o => o.Value == shipId && o.Hint == "Шаттл Аманды"), Is.True);
            Assert.That(command.GetCompletion(shell, [cardId, $"N{shipId}"]).Options.Any(o => o.Value == $"N{shipId}"), Is.True);
            Assert.That(command.GetCompletion(shell, [cardId, cardId]).Options.All(o => o.Value != cardId), Is.True);
            Assert.That(em.HasComponent<ShuttleDeedComponent>(card), Is.False, "Completion must not bind a card.");
        });
        await pair.CleanReturnAsync();
    }
}
#pragma warning restore RA0002
