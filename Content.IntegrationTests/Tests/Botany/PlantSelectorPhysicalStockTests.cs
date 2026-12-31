using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Botany.Systems;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.IntegrationTests.Tests.Botany;

[TestFixture]
public sealed class PlantSelectorPhysicalStockTests : InteractionTest
{
    [Test]
    public async Task SavedBufferRoundTripsUnboundedExactCents()
    {
        await Server.WaitAssertion(() =>
        {
            var serialization=Server.ResolveDependency<ISerializationManager>();
            const string stock="9999999999999999999999999999999999999999";
            const string escrow="1234567890123456789012345678900";
            var saved=new MappingDataNode { { "stockCents", stock }, { "escrowCents", escrow } };
            var buffer=serialization.Read<PlantSelectorBufferComponent>(saved);
            var written=(MappingDataNode)serialization.WriteValue(buffer,alwaysWrite:true);
            Assert.That(((ValueDataNode)written["stockCents"]).Value,Is.EqualTo(stock));
            Assert.That(((ValueDataNode)written["escrowCents"]).Value,Is.EqualTo(escrow));
        });
    }

    [Test]
    public async Task MountedStockDepositPartialWithdrawReservationAndEjectionArePhysical()
    {
        var analyzer=await SpawnTarget("PlantAnalyzer");
        await Server.WaitAssertion(() =>
        {
            var host=ToServer(analyzer);
            var e=SEntMan;
            var coords=e.GetCoordinates(TargetCoords);
            var module=e.SpawnEntity("PlantSelector",coords);
            var beaker=e.SpawnEntity("Beaker",coords);
            var slots=e.System<ItemSlotsSystem>();
            Assert.That(slots.TryInsert(host,PlantSelectorModuleComponent.SlotId,module,null),Is.True);
            Assert.That(e.System<SharedHandsSystem>().TryPickupAnyHand(SPlayer,beaker,animate:false),Is.True);
            var solutions=e.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetRefillableSolution(beaker,out var beakerSol,out _),Is.True);
            var beakerEntity=beakerSol!.Value;
            Assert.That(solutions.TryAddReagent(beakerEntity,"UnstableMutagen",FixedPoint2.FromCents(725)),Is.True);
            var payment=e.System<PlantSelectorPaymentSystem>();
            Assert.That(payment.TryDeposit(SPlayer,host,beaker,out var moved),Is.True);
            Assert.That(moved.Value,Is.EqualTo(725));
            Assert.That(beakerEntity.Comp.Solution.Volume.Value,Is.Zero);
            Assert.That(payment.TryReadStoredExact(module,out var stored),Is.True);
            Assert.That(stored,Is.EqualTo(new BigInteger(725)));
            Assert.That(payment.TryReadStoredExact(host,out _),Is.False);
            Assert.That(solutions.TryGetSolution(module,PlantSelectorSolutionGuardSystem.Stock,out _),Is.False);
            Assert.That(solutions.TryGetSolution(module,PlantSelectorSolutionGuardSystem.Escrow,out _),Is.False);

            var context=new SelectorPaymentContext(SPlayer,host,module,beaker,module);
            Assert.That(payment.TryReserveExact(context,4,out var reserved),Is.True);
            Assert.That(payment.TryReadStoredExact(module,out stored),Is.True);
            Assert.That(stored,Is.EqualTo(new BigInteger(325)));
            Assert.That(payment.TryWithdraw(SPlayer,host,beaker,out _),Is.False);
            reserved!.Dispose();
            payment.Update(0);
            Assert.That(payment.TryReadStoredExact(module,out stored),Is.True);
            Assert.That(stored,Is.EqualTo(new BigInteger(725)));

            // Mixture must be preserved unchanged.
            Assert.That(solutions.TryAddReagent(beakerEntity,"Water",1),Is.True);
            Assert.That(solutions.TryAddReagent(beakerEntity,"UnstableMutagen",1),Is.True);
            Assert.That(payment.TryDeposit(SPlayer,host,beaker,out _),Is.False);
            Assert.That(payment.TryWithdraw(SPlayer,host,beaker,out _),Is.False);
            Assert.That(beakerEntity.Comp.Solution.Volume.Value,Is.EqualTo(200));
            solutions.SplitSolution(beakerEntity,beakerEntity.Comp.Solution.Volume);

            // Actual bounded refill: leave 2.50 units of room in the held beaker.
            var max=beakerEntity.Comp.Solution.MaxVolume;
            Assert.That(solutions.TryAddReagent(beakerEntity,"UnstableMutagen",max-FixedPoint2.FromCents(250)),Is.True);
            var verbs=new GetVerbsEvent<AlternativeVerb>(SPlayer,host,beaker,
                e.GetComponent<HandsComponent>(SPlayer),true,true,true,new List<VerbCategory>());
            e.EventBus.RaiseLocalEvent(host,verbs);
            Assert.That(verbs.Verbs.Any(v=>v.Text==Loc.GetString("plant-selector-withdraw-verb")),Is.True);
            Assert.That(payment.TryWithdraw(SPlayer,host,beaker,out moved),Is.True);
            Assert.That(moved.Value,Is.EqualTo(250));
            Assert.That(beakerEntity.Comp.Solution.Volume,Is.EqualTo(max));
            Assert.That(payment.TryReadStoredExact(module,out stored),Is.True);
            Assert.That(stored,Is.EqualTo(new BigInteger(475)));

            Assert.That(slots.TryEject(host,PlantSelectorModuleComponent.SlotId,null,out var ejected),Is.True);
            Assert.That(ejected,Is.EqualTo(module));
            Assert.That(payment.TryReadStoredExact(module,out stored),Is.True);
            Assert.That(stored,Is.EqualTo(new BigInteger(475)));
            Assert.That(payment.TryReserveExact(context,4,out _),Is.False);
            var standalone=context with {Host=module};
            Assert.That(payment.TryReserveExact(standalone,4,out var committed),Is.True);
            Assert.That(committed!.TrySeal(),Is.True);
            committed.Dispose();
            payment.Update(0);
            Assert.That(payment.TryReadStoredExact(module,out stored),Is.True);
            Assert.That(stored,Is.EqualTo(new BigInteger(75)));
        });
    }

    [Test]
    public async Task DestroyedModuleDestroysStoredAndReservedContentsAndCannotMintRefund()
    {
        var target=await SpawnTarget("PlantSelector");
        await Server.WaitAssertion(() =>
        {
            var module=ToServer(target);
            var e=SEntMan;
            var beaker=e.SpawnEntity("Beaker",e.GetCoordinates(TargetCoords));
            Assert.That(e.System<SharedHandsSystem>().TryPickupAnyHand(SPlayer,beaker,animate:false),Is.True);
            var sol=e.System<SharedSolutionContainerSystem>();
            Assert.That(sol.TryGetRefillableSolution(beaker,out var container,out _),Is.True);
            Assert.That(sol.TryAddReagent(container!.Value,"UnstableMutagen",10),Is.True);
            var payment=e.System<PlantSelectorPaymentSystem>();
            Assert.That(payment.TryDeposit(SPlayer,module,beaker,out _),Is.True);
            var context=new SelectorPaymentContext(SPlayer,module,module,beaker,module);
            Assert.That(payment.TryReserveExact(context,4,out var reservation),Is.True);
            Assert.That(payment.TryReadStoredExact(module,out var unreserved),Is.True);
            Assert.That(unreserved,Is.EqualTo(new BigInteger(600)));
            Assert.That(payment.TryWithdraw(SPlayer,module,beaker,out _),Is.False);
            e.DeleteEntity(module);
            Assert.That(reservation!.IsCurrent,Is.False);
            Assert.That(reservation.TrySeal(),Is.False);
            reservation.Dispose();
            payment.Update(0);
            Assert.That(!e.EntityExists(module) || e.IsQueuedForDeletion(module),Is.True);
            Assert.That(container.Value.Comp.Solution.Volume.Value,Is.Zero);
            Assert.That(payment.TryReadStoredExact(module,out _),Is.False);
        });
    }
}
