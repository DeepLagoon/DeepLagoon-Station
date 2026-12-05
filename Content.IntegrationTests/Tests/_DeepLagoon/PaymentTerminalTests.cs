using System;
using System.Linq;
using System.Threading.Tasks;
using Content.Server._DeepLagoon.CrashRecovery;
using Content.Server._DeepLagoon.PaymentTerminal;
using Content.Server._NF.Bank;
using Content.Server.Database;
using Content.Server.Preferences.Managers;
using Content.Server.Lathe;
using Content.Server.Research.Systems;
using Content.Shared._DeepLagoon.PaymentTerminal;
using Content.Shared._Mono.Company;
using Content.Shared.Access.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Paper;
using Content.Shared.Research.Prototypes;
using Robust.Shared.Prototypes;
using Robust.Shared.Asynchronous;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class PaymentTerminalTests
{
    private static T Complete<T>(ITaskManager tasks, Task<T> task) { tasks.BlockWaitOnTask(task); return task.GetAwaiter().GetResult(); }

    [Test]
    public async Task ResearchedTerminalsBecomePrintableOnTheLinkedProtolathe()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var research = e.System<ResearchSystem>();
            var lathes = e.System<LatheSystem>();
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var all = new[] { "PaymentTerminal", "PaymentTerminalFrontier", "PaymentTerminalNfsd", "PaymentTerminalMedical", "PaymentTerminalMieyo", "PaymentTerminalBlackMarket" };
            foreach (var (serverPrototype, technologyId, expected) in new[]
            {
                ("ResearchAndDevelopmentServer", "DLPaymentTerminalCivilian", new[] { "PaymentTerminal", "PaymentTerminalFrontier", "PaymentTerminalMedical" }),
                ("ResearchAndDevelopmentServerTSFMC", "DLPaymentTerminalNfsd", new[] { "PaymentTerminalNfsd" }),
                ("ResearchAndDevelopmentServerMMC", "DLPaymentTerminalMieyo", new[] { "PaymentTerminalMieyo" }),
                ("ResearchAndDevelopmentServerRogues", "DLPaymentTerminalBlackMarket", new[] { "PaymentTerminalBlackMarket" }),
            })
            {
                var server = e.SpawnEntity(serverPrototype, MapCoordinates.Nullspace);
                var console = e.SpawnEntity("ComputerResearchAndDevelopment", MapCoordinates.Nullspace);
                var printer = e.SpawnEntity("Protolathe", MapCoordinates.Nullspace);
                var actor = e.SpawnEntity(null, MapCoordinates.Nullspace);
                research.RegisterClient(console, server);
                research.RegisterClient(printer, server);
                research.ModifyServerPoints(server, 1000);
                Assert.That(lathes.TryGetAvailableRecipes(printer, out var before), Is.True);
                Assert.That(before!.Any(recipe => all.Contains(recipe.Id)), Is.False, technologyId);
                Assert.That(research.UnlockTechnology(console, prototypes.Index<TechnologyPrototype>(technologyId), actor), Is.True, technologyId);
                Assert.That(lathes.TryGetAvailableRecipes(printer, out var after), Is.True);
                Assert.That(after!.Where(recipe => all.Contains(recipe.Id)).Select(recipe => recipe.Id),
                    Is.EquivalentTo(expected), technologyId);
                e.DeleteEntity(printer); e.DeleteEntity(console); e.DeleteEntity(server); e.DeleteEntity(actor);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BindingInvoicePaymentAndDeferredPaperReceiptEnforceIdentityAndDebitOnce()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        var server = pair.Server;
        var e = server.EntMan;
        var world = await pair.CreateTestMap();
        var owner = pair.Player!;
        var payer = await server.AddDummySession("terminal_payer");
        var prefs = server.ResolveDependency<IServerPreferencesManager>();
        await PoolManager.WaitUntil(server, () => prefs.TryGetCachedPreferences(payer.UserId, out _));
        var db = server.ResolveDependency<IServerDbManager>();
        var tasks = server.ResolveDependency<ITaskManager>();
        EntityUid terminal = default, ownerBody = default, payerBody = default, card = default;
        PaymentTerminalComponent comp = null!;
        Guid invoice = default;
        TerminalBankBalance ownerBefore = null!, payerBefore = null!;
        var ownerSlot = prefs.GetPreferences(owner.UserId).SelectedCharacterIndex;
        var payerSlot = prefs.GetPreferences(payer.UserId).SelectedCharacterIndex;
        void Swipe(EntityUid actor) => e.EventBus.RaiseLocalEvent(terminal, new InteractUsingEvent(actor, card, terminal, world.GridCoords));
        void Action(EntityUid actor, string action, string amount = "50", string currency = "spessos") => e.EventBus.RaiseLocalEvent(terminal,
            new PaymentTerminalAction(action, invoice, amount, currency, "trade") { Actor = actor, UiKey = PaymentTerminalUiKey.Key });
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(RecoveryCVars.Enabled, false);
            ownerBefore = Complete(tasks, db.ReadTerminalBankBalanceAsync(owner.UserId.UserId, ownerSlot))!;
            payerBefore = Complete(tasks, db.ReadTerminalBankBalanceAsync(payer.UserId.UserId, payerSlot))!;
            Assert.That(payerBefore.Balance, Is.GreaterThanOrEqualTo(50));
            ownerBody = e.SpawnEntity("MobHuman", world.GridCoords);
            payerBody = e.SpawnEntity("MobHuman", world.GridCoords);
            foreach (var (body, session, slot, before) in new[] { (ownerBody, owner, ownerSlot, ownerBefore), (payerBody, payer, payerSlot, payerBefore) })
            {
                var identity = e.EnsureComponent<BankCharacterComponent>(body);
                identity.User = session.UserId.UserId; identity.Slot = slot; identity.Profile = before.Profile;
                server.PlayerMan.SetAttachedEntity(session, body);
                e.System<BankSystem>().SetConfirmedBankBalance(body, before.Balance);
            }
            terminal = e.SpawnEntity("PaymentTerminal", world.GridCoords);
            comp = e.GetComponent<PaymentTerminalComponent>(terminal);
            card = e.SpawnEntity("ContractorIDCard", world.GridCoords);
            Swipe(ownerBody);
            Assert.That(comp.Owner, Is.EqualTo(owner.UserId.UserId));
            Swipe(payerBody);
            Action(payerBody, "unbind");
            Assert.That(comp.Owner, Is.EqualTo(owner.UserId.UserId), "Another ID must not rebind or unbind the terminal.");
            Action(ownerBody, "create");
            Assert.That(comp.Invoice, Is.Not.Null);
            invoice = comp.Invoice!.Id;
            Action(payerBody, "cancel");
            Action(ownerBody, "unbind");
            Action(ownerBody, "create", "999");
            Assert.That(comp.Invoice.Id, Is.EqualTo(invoice));
            Assert.That(comp.Invoice.Units, Is.EqualTo(50));
            Action(payerBody, "pay");
            Assert.That(comp.Busy, Is.False, "Opening the UI is not a swipe authorization for a newly issued invoice.");
            Swipe(payerBody);
            Action(payerBody, "pay");
            Action(payerBody, "pay");
        });
        await PoolManager.WaitUntil(server, () => !comp.Busy, 3600);
        await server.WaitAssertion(() =>
        {
            Assert.That(comp.Invoice, Is.Null);
            Assert.That(comp.Status, Is.EqualTo("paid"));
            Assert.That(comp.Receipts.Count, Is.EqualTo(1));
            Assert.That(comp.Receipts[0].Invoice, Is.EqualTo(invoice));
            Assert.That(comp.Paper.ContainedEntities, Is.Empty);
            Assert.That(Complete(tasks, db.ReadTerminalBankBalanceAsync(payer.UserId.UserId, payerSlot))!.Balance, Is.EqualTo(payerBefore.Balance - 50));
            Assert.That(Complete(tasks, db.ReadTerminalBankBalanceAsync(owner.UserId.UserId, ownerSlot))!.Balance, Is.EqualTo(ownerBefore.Balance + 50));
            Action(payerBody, "pay");
            Action(ownerBody, "unbind");
            Assert.That(comp.Owner, Is.EqualTo(Guid.Empty));
            Assert.That(comp.Receipts.Count, Is.EqualTo(1), "Unbinding must retain the paid receipt.");
            var sheet = e.SpawnEntity("Paper", world.GridCoords);
            Assert.That(e.System<SharedHandsSystem>().TryPickup(payerBody, sheet), Is.True);
            e.EventBus.RaiseLocalEvent(terminal, new InteractUsingEvent(payerBody, sheet, terminal, world.GridCoords));
            Assert.That(comp.Receipts, Is.Empty);
            var paper = e.GetComponent<PaperComponent>(sheet);
            Assert.That(paper.Content, Does.Contain(invoice.ToString("N")));
            Assert.That(paper.EditingDisabled, Is.True);
            Assert.That(comp.Paper.ContainedEntities, Is.Empty, "The loaded sheet itself is returned as the receipt.");
            Assert.That(Complete(tasks, db.ReadTerminalBankBalanceAsync(payer.UserId.UserId, payerSlot))!.Balance, Is.EqualTo(payerBefore.Balance - 50));
        });
        long hospitalBefore = 0;
        await server.WaitAssertion(() =>
        {
            var host = e.SpawnEntity(null, MapCoordinates.Nullspace);
            e.EnsureComponent<Content.Server._NF.SectorServices.StationSectorServiceHostComponent>(host);
            Assert.That(e.System<BankSystem>().TryGetBalance(Content.Shared._NF.Bank.Components.SectorBankAccount.Medical, out hospitalBefore), Is.True);
            terminal = e.SpawnEntity("PaymentTerminalMedical", world.GridCoords);
            comp = e.GetComponent<PaymentTerminalComponent>(terminal);
            e.EnsureComponent<CompanyComponent>(ownerBody).CompanyName = "Colonial";
            e.GetComponent<AccessComponent>(card).Tags.Add("Medical");
            Assert.That(e.System<SharedHandsSystem>().TryPickup(ownerBody, card), Is.True);
            Swipe(payerBody);
            Action(payerBody, "create");
            Assert.That(comp.Invoice, Is.Null, "A customer may open an organization terminal but cannot issue an invoice.");
            Swipe(ownerBody);
            Action(ownerBody, "create", "25", "LC");
            Assert.That(comp.Invoice, Is.Null, "Organization budgets cannot accept LC.");
            Action(ownerBody, "create", "25");
            Assert.That(comp.Invoice, Is.Not.Null);
            invoice = comp.Invoice!.Id;
            Swipe(payerBody);
            Action(payerBody, "pay");
        });
        await PoolManager.WaitUntil(server, () => !comp.Busy, 3600);
        await server.WaitAssertion(() =>
        {
            Assert.That(comp.Status, Is.EqualTo("paid"));
            Assert.That(comp.Invoice, Is.Null);
            Assert.That(comp.Receipts.Single().Invoice, Is.EqualTo(invoice));
            Assert.That(Complete(tasks, db.ReadTerminalBankBalanceAsync(payer.UserId.UserId, payerSlot))!.Balance, Is.EqualTo(payerBefore.Balance - 75));
            Assert.That(e.System<BankSystem>().TryGetBalance(Content.Shared._NF.Bank.Components.SectorBankAccount.Medical, out var after), Is.True);
            Assert.That(after, Is.GreaterThanOrEqualTo(hospitalBefore + 25));
        });
        await server.WaitAssertion(() =>
        {
            terminal = e.SpawnEntity("PaymentTerminal", world.GridCoords);
            comp = e.GetComponent<PaymentTerminalComponent>(terminal);
            e.EnsureComponent<Content.Shared._Mono.Traits.Physical.IronmanComponent>(ownerBody);
            Swipe(ownerBody);
            Action(ownerBody, "create");
            Assert.That(comp.Invoice, Is.Null, "A terminal must not bypass Ironman bank restrictions.");
            Assert.That(comp.Status, Is.EqualTo("bank_restricted"));
            Action(ownerBody, "create", "1", "LC");
            Assert.That(comp.Invoice?.Currency, Is.EqualTo("LC"), "LC remains an account currency independent of the character's bank.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SectorCreditOfAConfirmedInvoiceIsIdempotent()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, Connected = false });
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var host = e.SpawnEntity(null, MapCoordinates.Nullspace);
            e.EnsureComponent<Content.Server._NF.SectorServices.StationSectorServiceHostComponent>(host);
            var bank = e.System<BankSystem>();
            const Content.Shared._NF.Bank.Components.SectorBankAccount account = Content.Shared._NF.Bank.Components.SectorBankAccount.Medical;
            Assert.That(bank.TryGetBalance(account, out var before), Is.True);
            var invoice = Guid.NewGuid();
            Assert.That(bank.TryCreditTerminalPayment(invoice, account, 50), Is.True);
            Assert.That(bank.TryCreditTerminalPayment(invoice, account, 50), Is.True);
            Assert.That(bank.TryGetBalance(account, out var after), Is.True);
            Assert.That(after, Is.EqualTo(before + 50));
        });
        await pair.CleanReturnAsync();
    }
}
