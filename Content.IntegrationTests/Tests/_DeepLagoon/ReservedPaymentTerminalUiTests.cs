using System.Linq;
using System.Numerics;
using System.Reflection;
using Content.Client._DeepLagoon.PaymentTerminal;
using Content.IntegrationTests.Pair;
using Content.Server._NF.Bank;
using Content.Server.Database;
using Content.Server.Mind;
using Content.Server.Preferences.Managers;
using Content.Server.Station.Systems;
using Content.Shared._NF.Bank.Components;
using Content.Shared.Damage.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Events;
using Content.Shared.Inventory;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Asynchronous;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ReservedPaymentTerminalUiTests
{
    private static async Task<int> OpenIssuedTerminal(TestPair pair, string job, bool delayProfile = false)
    {
        var slot = -1;
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var server = pair.Server;
            var em = server.EntMan;
            var session = pair.Player!;
            var prefs = server.ResolveDependency<IServerPreferencesManager>().GetPreferences(session.UserId);
            var profile = (HumanoidCharacterProfile) prefs.SelectedCharacter;
            var mob = em.System<StationSpawningSystem>()
                .SpawnPlayerMob(map.GridCoords, job, profile, null, session: session);
            em.EnsureComponent<GodmodeComponent>(mob);
            var minds = em.System<MindSystem>();
            var mind = minds.GetOrCreateMind(session.UserId);
            minds.TransferTo(mind.Owner, mob);
            em.System<SharedRoleSystem>().MindAddJobRole(mind.Owner, silent: true, jobPrototype: job);
            server.PlayerMan.SetAttachedEntity(session, mob);

            // Use the account created by normal character spawning, without adding bank components.
            var bank = em.System<BankSystem>();
            var owner = em.GetComponent<BankCharacterComponent>(mob);
            Assert.That(em.HasComponent<BankAccountComponent>(mob), Is.True);
            Assert.That(owner.User, Is.EqualTo(session.UserId.UserId));
            Assert.That(owner.Slot, Is.EqualTo(prefs.SelectedCharacterIndex));
            var stored = server.ResolveDependency<IServerDbManager>().GetRecoveryProfile(owner.User, owner.Slot);
            server.ResolveDependency<ITaskManager>().BlockWaitOnTask(stored);
            Assert.That(stored.GetAwaiter().GetResult(), Is.EqualTo(owner.Profile));
            Assert.That(bank.TryGetCharacter(session, out _, out var current, out slot), Is.True);
            Assert.That(slot, Is.EqualTo(owner.Slot));
            Assert.That(bank.TryGetBalance(mob, out var balance), Is.True);
            Assert.That(balance, Is.EqualTo(current!.BankBalance));

            var inventory = em.System<InventorySystem>();
            Assert.That(inventory.TryUnequip(mob, "pocket1", out var terminal, force: true), Is.True);
            Assert.That(em.System<SharedHandsSystem>().TryPickupAnyHand(mob, terminal.Value, animate: false), Is.True);
            if (delayProfile)
                owner.Slot = -1; // Identity fails, so neither the open event nor the initial refresh sends state.
            var use = new UseInHandEvent(mob);
            em.EventBus.RaiseLocalEvent(terminal.Value, use);
            Assert.That(use.Handled, Is.True);
        });

        await pair.RunTicksSync(30);
        return slot;
    }

    // Advance a frame explicitly to test the retry intervals without waiting in real time.
    private static void Frame(PaymentTerminalWindow window, float seconds)
    {
        typeof(PaymentTerminalWindow).GetMethod("FrameUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [new FrameEventArgs(seconds)]);
    }

    [TestCase("DLReservedDoctor", false)]
    [TestCase("DLReservedWorker", false)]
    [TestCase("DLReservedGuard", false)]
    [TestCase("DLReservedManager", true)]
    public async Task IssuedTerminalOpensWithHotelInvoiceControls(string job, bool manager)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Destructive = true });
        await OpenIssuedTerminal(pair, job);
        await pair.Client.WaitAssertion(() =>
        {
            var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
            var loc = pair.Client.ResolveDependency<ILocalizationManager>();
            var window = ui.WindowRoot.Children.OfType<PaymentTerminalWindow>().Single();
            Assert.That(window.LoadStatus.Visible, Is.False);
            Assert.That(window.Retry.Visible, Is.False);
            Assert.That(window.Recipient.Text, Does.Contain(loc.GetString("dl-terminal-reserved-hotel")));
            Assert.That(window.Invoice.Text, Is.EqualTo(loc.GetString("dl-terminal-no-invoice")));
            Assert.That(window.Amount.Editable, Is.True);
            Assert.That(window.Create.Disabled, Is.False);
            Assert.That(window.Unbind.Visible, Is.False);
            Assert.That(window.Treasury.Visible, Is.EqualTo(manager));
            Assert.That(window.CashRow.Visible, Is.EqualTo(manager));

            window.Measure(new Vector2(1280, 720));
            window.Arrange(UIBox2.FromDimensions(Vector2.Zero, window.DesiredSize));
            void CheckVisible(Control control)
            {
                Assert.That(control.VisibleInTree, Is.True, control.ToString());
                Assert.That(control.Width, Is.Positive, control.ToString());
                Assert.That(control.Height, Is.Positive, control.ToString());
                var bounds = window.Scroll.GlobalRect;
                Assert.That(bounds.Contains(control.GlobalRect.TopLeft), Is.True, control.ToString());
                Assert.That(bounds.Contains(control.GlobalRect.BottomRight), Is.True, control.ToString());
            }

            CheckVisible(window.Recipient);
            CheckVisible(window.Invoice);
            CheckVisible(window.Purpose);
            CheckVisible(window.Currency);
            CheckVisible(window.Amount);
            CheckVisible(window.Create);
            CheckVisible(window.Pay);
            CheckVisible(window.Cancel);
            if (manager)
            {
                Assert.That(window.Treasury.Text, Is.Not.Empty);
                CheckVisible(window.Treasury);
                CheckVisible(window.Withdrawal);
                CheckVisible(window.Withdraw);
            }

            // Reopening at a larger UI scale can restore coordinates outside the new viewport.
            var root = ui.WindowRoot;
            var small = new Vector2(460, 315);
            LayoutContainer.SetPosition(window, new Vector2(737, 335));
            void Arrange()
            {
                root.InvalidateMeasure();
                root.Measure(small);
                root.Arrange(UIBox2.FromDimensions(Vector2.Zero, small));
            }
            Arrange();
            // The first pass resizes the window. The layout container then updates its
            // margins, so check the position after the next frame has applied them.
            for (var i = 0; i < 2; i++)
            {
                Frame(window, 0);
                Arrange();
            }
            Assert.That(window.Position.X, Is.GreaterThanOrEqualTo(0));
            Assert.That(window.Position.Y, Is.GreaterThanOrEqualTo(0));
            Assert.That(window.Position.X + window.Width, Is.LessThanOrEqualTo(small.X));
            Assert.That(window.Position.Y + window.Height, Is.LessThanOrEqualTo(small.Y));
            CheckVisible(window.Recipient);
            window.Scroll.VScroll = 10000;
            window.Scroll.Arrange(UIBox2.FromDimensions(window.Scroll.Position, window.Scroll.Size));
            Assert.That(window.Scroll.VScroll, Is.Positive);
            CheckVisible(manager ? window.Withdraw : window.Cancel);
            window.Close();
        });
        await pair.RunTicksSync(5);
        await pair.CleanReturnAsync();
    }

    [TestCase("DLReservedWorker", false)]
    [TestCase("DLReservedManager", true)]
    public async Task MissingProfileRetriesOnlyUntilStateArrives(string job, bool manualRetry)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Destructive = true });
        var slot = await OpenIssuedTerminal(pair, job, delayProfile: true);
        PaymentTerminalWindow window = null!;
        var requests = 0;
        await pair.Client.WaitAssertion(() =>
        {
            var ui = pair.Client.ResolveDependency<IUserInterfaceManager>();
            window = ui.WindowRoot.Children.OfType<PaymentTerminalWindow>().Single();
            Assert.That(window.LoadStatus.VisibleInTree, Is.True);
            Assert.That(window.LoadStatus.Text, Is.Not.Empty);
            Assert.That(window.Amount.Editable, Is.False);
            Assert.That(window.Create.Disabled && window.Pay.Disabled && window.Cancel.Disabled, Is.True);
            Assert.That(window.CashRow.Visible || window.Unbind.Visible || window.Retry.Visible, Is.False);
            // Start the clock here, after the frames used to open and synchronize the BUI.
            window.RequestState();
            window.RefreshRequested += () => requests++;
            Frame(window, 1);
            Assert.That(requests, Is.Zero);
            if (!manualRetry)
                return;

            foreach (var delay in new[] { 1, 4, 8 })
            {
                var before = requests;
                Frame(window, delay - 0.25f);
                Assert.That(requests, Is.EqualTo(before));
                Frame(window, 0.25f);
                Assert.That(requests, Is.EqualTo(before + 1));
            }
            Assert.That(window.Retry.Visible, Is.False);
            Frame(window, 2);
            Assert.That(window.Retry.VisibleInTree, Is.True);
            Frame(window, 60);
            Assert.That(requests, Is.EqualTo(3));
        });
        await pair.RunTicksSync(10);
        await pair.Server.WaitAssertion(() =>
        {
            var actor = pair.Player!.AttachedEntity!.Value;
            pair.Server.EntMan.GetComponent<BankCharacterComponent>(actor).Slot = slot;
        });
        await pair.Client.WaitAssertion(() =>
        {
            if (manualRetry)
            {
                var press = (Action<BaseButton.ButtonEventArgs>) typeof(BaseButton)
                    .GetField(nameof(BaseButton.OnPressed), BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window.Retry)!;
                press(new BaseButton.ButtonEventArgs(window.Retry, null!));
            }
            else
                Frame(window, 1);
            Assert.That(window.Retry.Visible, Is.False);
            Assert.That(requests, Is.EqualTo(manualRetry ? 4 : 1));
        });
        await pair.RunTicksSync(30);
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(window.LoadStatus.Visible || window.Retry.Visible, Is.False);
            Assert.That(window.Recipient.Text, Is.Not.Empty);
            Assert.That(window.Create.Disabled, Is.False);
            Assert.That(window.CashRow.Visible, Is.EqualTo(job == "DLReservedManager"));
            Frame(window, 60);
            Assert.That(requests, Is.EqualTo(manualRetry ? 4 : 1));
            window.Close();
        });
        await pair.RunTicksSync(5);
        await pair.CleanReturnAsync();
    }
}
