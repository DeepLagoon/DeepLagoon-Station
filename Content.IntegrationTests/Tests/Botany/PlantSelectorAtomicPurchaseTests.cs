#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Selector.Map;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Systems;
using Content.Shared.Botany.Traits.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorAtomicPurchaseTests
{
    // Test fixture only, never registered with the game. It simulates success/failure of
    // the external physical escrow contract while exercising the real plant ECS staging.
    private sealed class TestPayment(BigInteger initial) : ISelectorAtomicPaymentPort
    {
        public BigInteger Funds = initial;
        public bool FailSeal;
        public int Reservations;
        public bool TryGetAvailable(EntityUid source, out BigInteger available)
        {
            available = Funds;
            return true;
        }

        public bool TryReserveExact(SelectorPaymentContext context, BigInteger units,
            [NotNullWhen(true)] out ISelectorDebitReservation? reservation)
        {
            Reservations++;
            if (Funds < units)
            {
                reservation = null;
                return false;
            }
            Funds -= units;
            reservation = new Escrow(this, context.Source, units);
            return true;
        }

        private sealed class Escrow(TestPayment payment, EntityUid source, BigInteger units) : ISelectorDebitReservation
        {
            private bool _finished;
            public EntityUid PaymentSource => source;
            public BigInteger ReservedUnits => units;
            public bool IsCurrent => !_finished;
            public bool TrySeal()
            {
                if (payment.FailSeal || _finished)
                    return false;
                _finished = true;
                return true;
            }

            public void Dispose()
            {
                if (_finished)
                    return;
                _finished = true;
                payment.Funds += units;
            }
        }
    }

    [Test]
    public async Task ExistingLivingPlantRollsBackOnFailedDebitAndCommitsOnlyOnceOnRetry()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var plant = EntityUid.Invalid;
        var actor = EntityUid.Invalid;
        var host = EntityUid.Invalid;
        var payment = new TestPayment(10000) { FailSeal = true };

        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            plant = e.SpawnEntity("AloePlants", map.GridCoords);
            actor = e.SpawnEntity("MobHuman", map.GridCoords);
            host = e.SpawnEntity("PlantSelector", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            e.GetComponent<PlantHolderComponent>(plant).NextUpdate = System.TimeSpan.MaxValue;

            var ticket = Issue(e, actor, host, plant, payment, 1);
            // Trusted internal caller (BUI session checks are tested separately).
            var result = e.System<PlantSelectorAtomicPurchaseSystem>().Execute(ticket, () => true);
            Assert.That(result.Status, Is.EqualTo(SelectorAtomicStatus.DebitSealFailed));
            Assert.That(payment.Funds, Is.EqualTo(new BigInteger(10000)));
            Assert.That(e.GetComponent<PlantSelectorStateComponent>(plant).OwnedNodes, Is.EquivalentTo(new[] { "root" }));
        });

        await pair.RunTicksSync(3);
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(plant), Is.False);
            payment.FailSeal = false;
            var ticket = Issue(e, actor, host, plant, payment, 2);
            var atomic = e.System<PlantSelectorAtomicPurchaseSystem>();
            Assert.That(atomic.Execute(ticket, () => true).Committed, Is.True);
            Assert.That(payment.Funds, Is.EqualTo(10000 - ticket.Cost));
            Assert.That(e.GetComponent<PlantSelectorStateComponent>(plant).OwnedNodes,
                Is.EquivalentTo(new[] { "root" }.Concat(ticket.NewOwned)));
            Assert.That(atomic.Execute(ticket, () => true).Status, Is.EqualTo(SelectorAtomicStatus.AlreadyConsumed));
            Assert.That(payment.Reservations, Is.EqualTo(2));
            Assert.That(payment.Funds, Is.EqualTo(10000 - ticket.Cost));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TraySpeciesChangeRefundsFailedSealAndDebitsExactRouteOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var tray = e.SpawnEntity("hydroponicsTray", map.GridCoords);
            var plant = e.SpawnEntity("AmbrosiaVulgarisPlants", map.GridCoords);
            var actor = e.SpawnEntity("MobHuman", map.GridCoords);
            var host = e.SpawnEntity("PlantSelector", map.GridCoords);
            e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
            e.GetComponent<PlantHolderComponent>(plant).NextUpdate = TimeSpan.MaxValue;
            var purchase = e.System<PlantSelectorPurchaseSystem>();
            var transition = e.System<PlantSelectorTransitionSystem>();
            var atomic = e.System<PlantSelectorAtomicPurchaseSystem>();
            var payment = new TestPayment(10000) { FailSeal = true };
            SelectorAtomicTicket Ticket(long id)
            {
                Assert.That(purchase.TryReadView(plant, out var view, out _), Is.True);
                var target = view!.Map.Nodes.Single(n => n.TargetSpeciesId == "AmbrosiaDeusPlants").Id;
                var plan = view.Map.Nodes.Where(n => n.Id != "root" && (n.TargetSpeciesId == null || n.Id == target))
                    .Select(n => n.Id).ToArray();
                var request = new SelectorPurchaseRequest(view.Identity, plan, target);
                var quote = purchase.PrepareCommit(plant, host, request, payment);
                Assert.That(quote.Ready, Is.True);
                return SelectorAtomicTicket.TryCreate("tray-session", id,
                    new SelectorPaymentContext(actor,host,host,plant,host),request,quote,
                    quote.Quote!.Cost,quote.Quote.Steps.Select(x=>x.NodeId).ToArray(),payment)!;
            }
            var first = Ticket(1);
            Assert.That(atomic.Execute(first, () => true, transition, transition).Status,
                Is.EqualTo(SelectorAtomicStatus.DebitSealFailed));
            Assert.That(payment.Funds, Is.EqualTo(new BigInteger(10000)));
            Assert.That(e.GetComponent<PlantTrayComponent>(tray).PlantEntity, Is.EqualTo(plant));
            Assert.That(e.IsQueuedForDeletion(plant), Is.False);
            payment.FailSeal = false;
            var second = Ticket(2);
            Assert.That(atomic.Execute(second, () => true, transition, transition).Committed, Is.True);
            Assert.That(payment.Funds, Is.EqualTo(10000 - second.Cost));
            var replacement = e.GetComponent<PlantTrayComponent>(tray).PlantEntity!.Value;
            Assert.That(replacement, Is.Not.EqualTo(plant));
            Assert.That(e.GetComponent<MetaDataComponent>(replacement).EntityPrototype!.ID, Is.EqualTo("AmbrosiaDeusPlants"));
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(replacement), Is.False);
            Assert.That(atomic.Execute(second, () => true, transition, transition).Status,
                Is.EqualTo(SelectorAtomicStatus.AlreadyConsumed));
            Assert.That(payment.Reservations, Is.EqualTo(2));
            Assert.That(payment.Funds, Is.EqualTo(10000 - second.Cost));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HarvestWinnerFollowsActualAtomicBatchRollbackAndDescendant()
    {
        await using var pair = await PoolManager.GetServerClient();
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var maps = e.System<PlantSelectorMapSystem>();
            GenomeMap? found = null;
            string? last = null;
            string? regen = null;
            HashSet<string>? prereqs = null;
            foreach (var species in new[] { "AloePlants", "PotatoPlants", "TomatoPlants", "BananaPlants",
                "AmbrosiaDeusPlants", "AmbrosiaVulgarisPlants", "CoffeePlants", "WheatPlants", "CherryPlants",
                "ApplePlants", "CornPlants", "RicePlants", "CarrotPlants", "OrangePlants" })
            {
                if (!maps.TryGetMap(species, out var map))
                    continue;
                var l = map.Nodes.FirstOrDefault(n => n.PropertyId == "last")?.Id;
                var r = map.Nodes.FirstOrDefault(n => n.PropertyId == "regen")?.Id;
                if (l == null || r == null)
                    continue;
                var root = new HashSet<string>(StringComparer.Ordinal) { "root" };
                var pathL = GenomePurchase.QuotePathRequirements(map, root,
                    map.Nodes.Where(n => n.Kind != NodeKind.Transition && n.Id != r).Select(n => n.Id), l);
                var pathR = GenomePurchase.QuotePathRequirements(map, root,
                    map.Nodes.Where(n => n.Kind != NodeKind.Transition && n.Id != l).Select(n => n.Id), r);
                if (!pathL.Accepted || !pathR.Accepted)
                    continue;
                var initial = root.Concat(pathL.NewOwned).Concat(pathR.NewOwned)
                    .Where(id => id != l && id != r).ToHashSet(StringComparer.Ordinal);
                if (GenomePurchase.QuotePlan(map, initial, [], BigInteger.Zero).Error != PurchaseError.Empty)
                    continue;
                found = map;
                last = l;
                regen = r;
                prereqs = initial;
                break;
            }
            Assume.That(found, Is.Not.Null, "Both independent keystones must occur in the actual round map.");
            var selected = found!;
            var lastId = last!;
            var regenId = regen!;
            var initialOwned = prereqs!;
            var actor = e.SpawnEntity("MobHuman", testMap.GridCoords);
            var host = e.SpawnEntity("PlantSelector", testMap.GridCoords);
            var atomic = e.System<PlantSelectorAtomicPurchaseSystem>();
            var selector = e.System<PlantSelectorStateSystem>();
            var effective = e.System<PlantSelectorEffectiveStatsSystem>();
            var plants = e.System<PlantSystem>();
            var payment = new TestPayment(BigInteger.One << 80);
            var requestId = 0L;
            EntityUid NewPlant()
            {
                var plant = e.SpawnEntity(selected.SpeciesId, testMap.GridCoords);
                var tray = e.SpawnEntity("hydroponicsTray", testMap.GridCoords);
                e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
                e.GetComponent<PlantHolderComponent>(plant).NextUpdate = TimeSpan.MaxValue;
                var state = selector.BindToMap(plant, selected.RoundSeed, selected.SpeciesId);
                state.OwnedNodes.UnionWith(initialOwned);
                return plant;
            }
            PlantSelectorStateComponent State(EntityUid plant) => e.GetComponent<PlantSelectorStateComponent>(plant);
            void Buy(EntityUid plant, params string[] nodes)
            {
                var ticket = Issue(e, actor, host, plant, payment, ++requestId, nodes);
                Assert.That(atomic.Execute(ticket, () => true).Committed, Is.True);
                Assert.That(atomic.Execute(ticket, () => true).Status, Is.EqualTo(SelectorAtomicStatus.AlreadyConsumed));
            }
            PlantSelectorEffectiveStats Read(EntityUid plant)
            {
                Assert.That(effective.TryGetStats(plant, selected.SpeciesId, out var stats), Is.True);
                Assert.That(stats.AppliedSelectorState, Is.True);
                return stats;
            }
            var simultaneous = NewPlant();
            var originalFunds = payment.Funds;
            payment.FailSeal = true;
            var failed = Issue(e, actor, host, simultaneous, payment, ++requestId, [lastId, regenId]);
            Assert.That(atomic.Execute(failed, () => true).Status, Is.EqualTo(SelectorAtomicStatus.DebitSealFailed));
            Assert.That(State(simultaneous).HarvestSingleOverride, Is.Null);
            Assert.That(State(simultaneous).OwnedNodes, Is.EquivalentTo(initialOwned));
            Assert.That(payment.Funds, Is.EqualTo(originalFunds));
            Assert.That(atomic.Execute(failed, () => true).Status, Is.EqualTo(SelectorAtomicStatus.AlreadyConsumed));
            payment.FailSeal = false;
            Buy(simultaneous, lastId, regenId);
            Assert.That(State(simultaneous).HarvestSingleOverride, Is.False);
            Assert.That(Read(simultaneous).HarvestMode, Is.Not.EqualTo(HarvestType.NoRepeat));

            var once = NewPlant();
            Buy(once, regenId);
            Assert.That(State(once).HarvestSingleOverride, Is.False);
            var beforeLast = State(once).OwnedNodes.ToArray();
            var fundsBeforeLast = payment.Funds;
            payment.FailSeal = true;
            var failedLast = Issue(e, actor, host, once, payment, ++requestId, [lastId]);
            Assert.That(atomic.Execute(failedLast, () => true).Status, Is.EqualTo(SelectorAtomicStatus.DebitSealFailed));
            Assert.That(State(once).HarvestSingleOverride, Is.False);
            Assert.That(State(once).OwnedNodes, Is.EquivalentTo(beforeLast));
            Assert.That(payment.Funds, Is.EqualTo(fundsBeforeLast));
            payment.FailSeal = false;
            Buy(once, lastId);
            Assert.That(State(once).HarvestSingleOverride, Is.True);
            Assert.That(Read(once).HarvestMode, Is.EqualTo(HarvestType.NoRepeat));
            Assert.That(plants.GetOperationalStats(once).HarvestMode, Is.EqualTo(HarvestType.NoRepeat));

            var repeat = NewPlant();
            Buy(repeat, lastId);
            Buy(repeat, regenId);
            Assert.That(State(repeat).HarvestSingleOverride, Is.False);
            Assert.That(Read(repeat).HarvestMode, Is.EqualTo(Read(simultaneous).HarvestMode));
            Assert.That(Read(once).Yield, Is.EqualTo(Read(repeat).Yield));
            Assert.That(Read(once).Yield, Is.EqualTo(Read(simultaneous).Yield));
            Assert.That(State(once).OwnedNodes, Is.EquivalentTo(State(repeat).OwnedNodes));
            Assert.That(State(once).OwnedNodes, Is.EquivalentTo(State(simultaneous).OwnedNodes));

            // Real same-species seed packet and native planting preserve the acquisition bit.
            var botany = e.System<BotanySystem>();
            var packet = botany.SpawnSeedPacket(e.GetComponent<PlantDataComponent>(once), selected.SpeciesId,
                once, testMap.GridCoords, actor);
            var seed = e.GetComponent<SeedComponent>(packet);
            var snapshot = seed.PlantData!.Value;
            Assert.That(State(snapshot).HarvestSingleOverride, Is.True);
            Assert.That(State(snapshot).OwnedNodes, Is.Not.SameAs(State(once).OwnedNodes));
            var childTray = e.SpawnEntity("hydroponicsTray", testMap.GridCoords);
            var planting = new PlantingSeedAttemptEvent((packet, seed), actor);
            e.EventBus.RaiseLocalEvent(childTray, ref planting);
            var child = e.GetComponent<PlantTrayComponent>(childTray).PlantEntity!.Value;
            Assert.That(State(child).HarvestSingleOverride, Is.True);
            Assert.That(Read(child).HarvestMode, Is.EqualTo(HarvestType.NoRepeat));
            var ordinary = botany.ClonePlantSnapshotData(child, inheritSelectorState: false)!.Value;
            Assert.That(e.HasComponent<PlantSelectorStateComponent>(ordinary), Is.False);
            botany.DeletePlantSnapshot(ordinary);
            Assert.That(selector.BindToMap(child, "different-round", selected.SpeciesId).HarvestSingleOverride, Is.Null);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task StudyRenewsSamplingOnlyForCommittedLivingTarget()
    {
        await using var pair = await PoolManager.GetServerClient();
        var testMap = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var e = pair.Server.EntMan;
            var actor = e.SpawnEntity("MobHuman", testMap.GridCoords);
            var host = e.SpawnEntity("PlantSelector", testMap.GridCoords);
            var botany = e.System<BotanySystem>();
            var holders = e.System<PlantHolderSystem>();
            var atomic = e.System<PlantSelectorAtomicPurchaseSystem>();
            var purchase = e.System<PlantSelectorPurchaseSystem>();
            var payment = new TestPayment(10000) { FailSeal = true };
            EntityUid NewMarkedPlant()
            {
                var tray = e.SpawnEntity("hydroponicsTray", testMap.GridCoords);
                var plant = e.SpawnEntity("AmbrosiaDeusPlants", testMap.GridCoords);
                e.System<PlantTraySystem>().PlantingPlantInTray(tray, plant);
                var holder = e.GetComponent<PlantHolderComponent>(plant);
                holder.NextUpdate = TimeSpan.MaxValue;
                holders.AdjustsHealth(plant, -20);
                holder.Age = 12;
                e.EnsureComponent<PlantTraitSampledComponent>(plant);
                return plant;
            }
            var parent = NewMarkedPlant();
            var other = NewMarkedPlant();
            // A detached packet already holds an independent snapshot of the old sampled trait.
            var packet = botany.SpawnSeedPacket(e.GetComponent<PlantDataComponent>(parent), "AmbrosiaDeusPlants",
                parent, testMap.GridCoords, actor);
            var snapshot = e.GetComponent<SeedComponent>(packet).PlantData!.Value;
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(snapshot), Is.True);
            var parentHolder = e.GetComponent<PlantHolderComponent>(parent);
            var health = parentHolder.Health;
            var age = parentHolder.Age;
            var funds = payment.Funds;
            var failed = Issue(e, actor, host, parent, payment, 1);
            Assert.That(atomic.Execute(failed, () => true).Status, Is.EqualTo(SelectorAtomicStatus.DebitSealFailed));
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(parent), Is.True);
            Assert.That(payment.Funds, Is.EqualTo(funds));
            Assert.That(parentHolder.Health, Is.EqualTo(health));
            Assert.That(parentHolder.Age, Is.EqualTo(age));

            payment.FailSeal = false;
            var committed = Issue(e, actor, host, parent, payment, 2);
            Assert.That(atomic.Execute(committed, () => true).Committed, Is.True);
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(parent), Is.False);
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(other), Is.True);
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(snapshot), Is.True);
            Assert.That(parentHolder.Health, Is.EqualTo(health));
            Assert.That(parentHolder.Age, Is.EqualTo(age));
            Assert.That(parentHolder.Dead, Is.False);
            Assert.That(payment.Funds, Is.EqualTo(funds - committed.Cost));

            // Simulate fresh native 30%-chance sampling mark; replay/empty/preflight must not clear it.
            e.EnsureComponent<PlantTraitSampledComponent>(parent);
            Assert.That(atomic.Execute(committed, () => true).Status, Is.EqualTo(SelectorAtomicStatus.AlreadyConsumed));
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(parent), Is.True);
            Assert.That(purchase.TryReadView(parent, out var current, out _), Is.True);
            Assert.That(purchase.PrepareCommit(parent, host, new SelectorPurchaseRequest(current!.Identity, [], null), payment).Ready, Is.False);
            Assert.That(purchase.PrepareCommit(parent, host,
                new SelectorPurchaseRequest(current.Identity, committed.NewOwned, null), payment).Ready, Is.False);
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(parent), Is.True);

            // Successful study on an existing detached seed's snapshot never renews it or its parent.
            var seedStudy = Issue(e, actor, host, packet, payment, 3);
            Assert.That(atomic.Execute(seedStudy, () => true).Committed, Is.True);
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(snapshot), Is.True);
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(parent), Is.True);
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(other), Is.True);

            // Death between quote and confirmation is a rejected study, never a resurrection/reset.
            var dead = NewMarkedPlant();
            var deadTicket = Issue(e, actor, host, dead, payment, 4);
            holders.AdjustsHealth(dead, -1000);
            Assert.That(atomic.Execute(deadTicket, () => true).Committed, Is.False);
            Assert.That(e.HasComponent<PlantTraitSampledComponent>(dead), Is.True);
            Assert.That(e.GetComponent<PlantHolderComponent>(dead).Dead, Is.True);
            Assert.That(e.GetComponent<PlantHolderComponent>(dead).Health, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    private static SelectorAtomicTicket Issue(IEntityManager e, EntityUid actor, EntityUid host, EntityUid specimen,
        TestPayment payment, long requestId, IReadOnlyList<string>? plan = null)
    {
        var purchase = e.System<PlantSelectorPurchaseSystem>();
        Assert.That(purchase.TryReadView(specimen, out var view, out _), Is.True);
        var edge = view!.Map.Edges.First(e => e.From == "root" || e.To == "root");
        var node = edge.From == "root" ? edge.To : edge.From;
        var request = new SelectorPurchaseRequest(view.Identity, plan ?? new[] { node }, null);
        var quote = purchase.PrepareCommit(specimen, host, request, payment);
        Assert.That(quote.Ready, Is.True);
        return SelectorAtomicTicket.TryCreate("test-session", requestId,
            new SelectorPaymentContext(actor, host, host, specimen, host),
            request, quote, quote.Quote!.Cost, quote.Quote.Steps.Select(step => step.NodeId).ToArray(), payment)!;
    }
}
