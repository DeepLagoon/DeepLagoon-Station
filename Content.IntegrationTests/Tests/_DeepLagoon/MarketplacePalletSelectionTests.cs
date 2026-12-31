#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client._DeepLagoon.Economy;
using Content.Client._DeepLagoon.WebUI;
using Content.Shared._DeepLagoon.Economy;
using Content.Shared._DeepLagoon.WebUI;
using Content.Shared.Database;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Localization;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class MarketplacePalletSelectionTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Act(TradeWindow window, string action, string payload = "{}") => typeof(TradeWindow)
        .GetMethod("OnWebAction", Flags)!.Invoke(window, [action, payload]);

    [TestCase(true)]
    [TestCase(false)]
    public async Task PalletRefreshCannotRetargetSupplyConfirmationOrSaleDraft(bool buyOrder)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            var cfg = pair.Client.ResolveDependency<IConfigurationManager>();
            var style = cfg.GetCVar(WebUiCVars.WindowStyles);
            cfg.SetCVar(WebUiCVars.WindowStyles, WindowInterfaceStyle.WithChoice(style, "SectorMarket", false));
            try
            {
                using var window = new TradeWindow(_ => { });
                // Distinct crop lines can have the same prototype, display name and
                // condition while the seller considers one much more valuable.
                var ordinary = new TradeItemView(new NetEntity(123), "Tomato", "FoodTomato", 100, 0, 1);
                var prized = ordinary with { Entity = new NetEntity(124) };
                var offer = new TradeOfferView(Guid.NewGuid(), false, true, "Crew", "Tomato", "Ordinary food", 20,
                    20, 100, 0, 1, long.MaxValue) { Prototype = "FoodTomato" };
                TradeSnapshot State(params TradeItemView[] fruits) => new() { Token = Guid.NewGuid(), Status = "ready",
                    Bank = 1000, Items = fruits, Offers = [offer], Pages = 1 };
                TradeItemView? Selected() => (TradeItemView?)typeof(TradeWindow).GetProperty("Item", Flags)!.GetValue(window);
                TradeRequest? Outgoing() => (TradeRequest?)typeof(TradeWindow).GetField("_outgoing", Flags)!.GetValue(window);
                window.OpenCentered();
                window.Update(State(ordinary, prized));
                if (buyOrder)
                    Act(window, "prepare", "{\"id\":\"" + offer.Id + "\"}");
                else
                {
                    Act(window, "section", "{\"value\":\"create\"}");
                    Act(window, "price", "{\"value\":\"20\"}");
                }
                Assert.That(Selected()?.Entity, Is.EqualTo(ordinary.Entity));

                // Pallets can return in a different order each board update without
                // the chosen physical fruit changing. An actual removal is different.
                window.Update(State(prized, ordinary));
                Assert.That(Selected()?.Entity, Is.EqualTo(ordinary.Entity));
                window.Update(State(prized));
                Assert.That(Selected(), Is.Null, "A missing selected fruit must never select a substitute.");
                Act(window, buyOrder ? "confirm" : "publish");
                Assert.That(Outgoing(), Is.Null, "A pending supply or old sale draft must not submit another fruit.");
                window.Update(State(prized));
                Assert.That(Selected(), Is.Null, "A later refresh cannot undo the explicit-choice requirement.");
                if (buyOrder)
                {
                    Act(window, "prepare", "{\"id\":\"" + offer.Id + "\"}");
                    Act(window, "confirm");
                    Assert.That(Selected(), Is.Null, "Even reopening the order must require an explicit item choice.");
                    Assert.That(Outgoing(), Is.Null);
                }

                // The trader can still intentionally choose the remaining item and
                // proceed; the expected exact new UID then reaches the real request.
                Act(window, "item", "{\"id\":\"" + prized.Entity + "\"}");
                Assert.That(Selected()?.Entity, Is.EqualTo(prized.Entity));
                if (buyOrder)
                    Act(window, "prepare", "{\"id\":\"" + offer.Id + "\"}");
                Act(window, buyOrder ? "confirm" : "publish");
                Assert.That(Outgoing()?.Action, Is.EqualTo(buyOrder ? TradeAction.Deal : TradeAction.Sell));
                Assert.That(Outgoing()?.Item, Is.EqualTo(prized.Entity));
            }
            finally { cfg.SetCVar(WebUiCVars.WindowStyles, style); }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true, null)]
    [TestCase(false, null)]
    [TestCase(false, "account_offer_limit")]
    [TestCase(true, "server_offer_limit")]
    public async Task NativePalletReselectionClearsOnlyMissingItemError(bool buyOrder, string? quotaStatus)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var client = pair.Client;
        var cfg = client.ResolveDependency<IConfigurationManager>();
        var oldStyle = cfg.GetCVar(WebUiCVars.WindowStyles);
        TradeWindow window = default!;
        var sent = new List<TradeRequest>();
        var ordinary = new TradeItemView(new NetEntity(123), "Tomato", "FoodTomato", 100, 0, 1);
        var prized = ordinary with { Entity = new NetEntity(124) };
        var offer = new TradeOfferView(Guid.NewGuid(), false, true, "Crew", "Tomato", "Ordinary food", 20,
            20, 100, 0, 1, long.MaxValue) { Prototype = "FoodTomato" };
        string gone = string.Empty, otherError = string.Empty, recoveredStatus = string.Empty;
        try
        {
            await client.WaitAssertion(() =>
            {
                cfg.SetCVar(WebUiCVars.WindowStyles, WindowInterfaceStyle.WithChoice(oldStyle, "SectorMarket", false));
                window = new TradeWindow(sent.Add);
                window.OpenCentered();
                if (!buyOrder)
                    Field<TabContainer>("_tabs").CurrentTab = 1;
                window.Update(State(ordinary, prized));
                gone = L("status-pallet_item_gone");
                otherError = L("status-wallet_locked");
                recoveredStatus = L("status-ready");
                Assert.That(Field<BoxContainer>("_native").Visible, Is.True);
                Assert.That(Selected()?.Entity, Is.EqualTo(ordinary.Entity));

                // A local error not caused by a missing pallet item must not be
                // discarded merely because the player picks a physical object.
                typeof(TradeWindow).GetMethod("Error", Flags)!.Invoke(window, ["status-wallet_locked"]);
            });
            await pair.RunTicksSync(3);
            await Pick(2);
            await client.WaitAssertion(() =>
            {
                Assert.That(Selected()?.Entity, Is.EqualTo(prized.Entity));
                Assert.That(Field<string>("_localError"), Is.EqualTo(otherError));
            });
            await Pick(1);
            await client.WaitAssertion(() =>
            {
                Assert.That(Selected()?.Entity, Is.EqualTo(ordinary.Entity));
                window.Update(State(ordinary, prized));
            });
            await pair.RunTicksSync(3);
            if (buyOrder)
                await ClickDetail("supply");

            await client.WaitAssertion(() =>
            {
                if (buyOrder)
                    Assert.That(Field<TradeOfferView?>("_confirmation")?.Id, Is.EqualTo(offer.Id));
                // Reordering preserves the exact physical UID.
                window.Update(State(prized, ordinary));
                Assert.That(Selected()?.Entity, Is.EqualTo(ordinary.Entity));
                var board = State(prized);
                if (quotaStatus != null)
                {
                    // A snapshot may carry both a board and a status. Removing the
                    // chosen UID masks the status only until an intentional selection.
                    board.Status = quotaStatus;
                    board.ActiveOffers = board.OfferLimit = 150;
                    recoveredStatus = quotaStatus == "account_offer_limit"
                        ? Loc.GetString("dl-trade-status-account_offer_limit", ("active", 150), ("limit", 150))
                        : Loc.GetString("dl-trade-status-server_offer_limit", ("limit", LagoonEconomyRules.MarketServerLimit));
                }
                window.Update(board);
                Assert.That(Selected(), Is.Null, "Disappearing UID must never silently select the remaining fruit.");
                Assert.That(Field<string>("_localError"), Is.EqualTo(gone));
                Assert.That(Field<RichTextLabel>("_status").Text, Is.EqualTo(gone));
                if (buyOrder)
                    Assert.That(Field<TradeOfferView?>("_confirmation"), Is.Null);
                else
                {
                    Assert.That(Field<RichTextLabel>("_validation").Text, Is.EqualTo(gone));
                    Assert.That(Field<Button>("_publish").Disabled, Is.True);
                }
            });
            await pair.RunTicksSync(3);
            if (!buyOrder)
            {
                // Use the real, disabled sell button. A stale draft must not
                // queue a mutation, even when the remaining fruit looks identical.
                await Click(Field<Button>("_publish"));
                await client.WaitAssertion(AssertNoMutation);
            }

            // Selecting the placeholder is not a valid reselection. Preserve
            // the missing-item error and do not silently select any fruit.
            await Pick(0);
            await client.WaitAssertion(() =>
            {
                Assert.That(Selected(), Is.Null);
                Assert.That(Field<string>("_localError"), Is.EqualTo(gone));
                AssertNoMutation();
            });

            // Select the remaining physical fruit through the real native popup;
            // do not send a new snapshot between the error and the reselection.
            await Pick(1);
            await client.WaitAssertion(() =>
            {
                Assert.That(Selected()?.Entity, Is.EqualTo(prized.Entity));
                Assert.That(Field<string>("_localError"), Is.Empty,
                    "Explicit native selection of a valid pallet item must clear the obsolete missing-item error.");
                Assert.That(Field<RichTextLabel>("_status").Text, Is.EqualTo(recoveredStatus),
                    "The visible top status must recover immediately, not on the next network refresh.");
                if (buyOrder)
                    Assert.That(Descendants(Field<BoxContainer>("_detail")).OfType<RichTextLabel>()
                        .Any(label => label.Text == gone), Is.False);
                else
                {
                    Assert.That(Field<RichTextLabel>("_validation").Text, Is.Null.Or.Empty);
                    Assert.That(Field<Button>("_publish").Disabled, Is.False);
                }
                AssertNoMutation();

                if (quotaStatus != null)
                {
                    // A real tokenless quota rejection carries totals but no pallet
                    // entries. It must update the status without dropping the new UID.
                    window.Update(new TradeSnapshot
                    {
                        Status = "account_offer_limit", ActiveOffers = 100, OfferLimit = 100,
                    });
                    Assert.That(Selected()?.Entity, Is.EqualTo(prized.Entity));
                    Assert.That(Field<Button>("_offerCount").Text, Does.Contain("100/100"));
                    Assert.That(Field<RichTextLabel>("_status").Text,
                        Is.EqualTo(Loc.GetString("dl-trade-status-account_offer_limit", ("active", 100), ("limit", 100))));
                    AssertNoMutation();
                }
            });
            if (buyOrder)
            {
                await ClickDetail("supply");
                await pair.RunTicksSync(3);
                await ClickDetail("confirm");
            }
            else
                await Click(Field<Button>("_publish"));

            await client.WaitAssertion(() =>
            {
                var request = Field<TradeRequest?>("_outgoing") ?? sent.LastOrDefault(IsMutation);
                Assert.That(request, Is.Not.Null);
                Assert.That(request!.Action, Is.EqualTo(buyOrder ? TradeAction.Deal : TradeAction.Sell));
                Assert.That(request.Item, Is.EqualTo(prized.Entity), "Only the deliberately reselected UID may be submitted.");
            });
        }
        finally
        {
            await client.WaitPost(() =>
            {
                // Close removes the native tree and its popup/key-event
                // subscriptions. Control.Dispose is obsolete for UI controls.
                window?.Close();
                cfg.SetCVar(WebUiCVars.WindowStyles, oldStyle);
            });
        }
        await pair.CleanReturnAsync();

        TradeSnapshot State(params TradeItemView[] fruits) => new()
        {
            Token = Guid.NewGuid(), Status = "ready", Bank = 1000, Items = fruits, Offers = [offer], Pages = 1,
        };

        T Field<T>(string name) => (T)typeof(TradeWindow).GetField(name, Flags)!.GetValue(window)!;
        TradeItemView? Selected() => (TradeItemView?)typeof(TradeWindow).GetProperty("Item", Flags)!.GetValue(window);
        static string L(string key) => Loc.GetString("dl-trade-" + key);
        static bool IsMutation(TradeRequest request) => request.Action is TradeAction.Deal or TradeAction.Sell;

        void AssertNoMutation()
        {
            Assert.That(Field<TradeRequest?>("_outgoing"), Is.Null);
            Assert.That(sent.Any(IsMutation), Is.False);
        }

        static IEnumerable<Control> Descendants(Control root)
        {
            foreach (var child in root.Children)
            {
                yield return child;
                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }

        async Task Pick(int index)
        {
            OptionButton picker = default!;
            await client.WaitAssertion(() =>
            {
                picker = buyOrder
                    ? Descendants(Field<BoxContainer>("_detail")).OfType<OptionButton>().Single(b => b.Name == "TradeSupplyItem")
                    : Field<OptionButton>("_items");
                Assert.That(picker.VisibleInTree, Is.True);
                Assert.That(picker.GetItemId(index), Is.EqualTo(index - 1));
            });
            await Click(picker);
            await pair.RunTicksSync(3);
            Button option = default!;
            await client.WaitAssertion(() =>
            {
                var buttons = Descendants(picker.OptionsScroll).OfType<Button>().ToArray();
                Assert.That(buttons.Length, Is.EqualTo(picker.ItemCount));
                option = buttons[index];
                Assert.That(option.VisibleInTree, Is.True, "Use the actual open option popup.");
            });
            await Click(option);
            await pair.RunTicksSync(3);
        }

        async Task ClickDetail(string label)
        {
            Button button = default!;
            await client.WaitAssertion(() =>
                button = Descendants(Field<BoxContainer>("_detail")).OfType<Button>().Single(b => b.Text == L(label)));
            await Click(button);
        }

        async Task Click(BaseButton button)
        {
            Robust.Shared.Map.ScreenCoordinates point = default;
            await client.WaitAssertion(() =>
                point = new Robust.Shared.Map.ScreenCoordinates(button.GlobalPixelPosition + button.PixelSize / 2f,
                    button.Window?.Id ?? default));
            foreach (var key in new[] { BoundKeyState.Down, BoundKeyState.Up })
                await client.DoGuiEvent(button, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick,
                    key, point, default, Vector2.Zero, Vector2.Zero));
        }
    }
}
