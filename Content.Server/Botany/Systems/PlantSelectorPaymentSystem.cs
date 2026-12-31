using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared.ActionBlocker;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Examine;
using Content.Shared.GameTicking;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Item;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Localization;
using Robust.Shared.Network;

namespace Content.Server.Botany.Systems;

[ByRefEvent]
public readonly record struct SelectorStockChangedEvent(EntityUid Module);

/// <summary>Server-owned bluespace buffer of real drained pure mutagen, in exact unbounded cents.
/// Only vessel exchange and exact escrow may change contents; UI reads unreserved stock.</summary>
public sealed partial class PlantSelectorPaymentSystem : EntitySystem, ISelectorAtomicPaymentPort
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SolutionTransferSystem _transfer = default!;

    private sealed record Held(SelectorPhysicalReservation Reservation, PlantSelectorBufferComponent Buffer);
    private readonly Dictionary<EntityUid,Held> _reserved = new();
    private readonly HashSet<EntityUid> _moving = new();
    private readonly HashSet<EntityUid> _dirtySolutions = new();
    private readonly HashSet<EntityUid> _dirtyModules = new();
    private readonly HashSet<EntityUid> _recoverOrphans = new();
    private readonly HashSet<EntityUid> _reported = new();
    private bool _updating;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantSelectorBufferComponent, ComponentStartup>((uid,_,_)=>_recoverOrphans.Add(uid));
        SubscribeLocalEvent<PlantSelectorModuleComponent, InteractUsingEvent>(OnModuleDeposit, before: [typeof(ItemSlotsSystem)]);
        SubscribeLocalEvent<PlantAnalyzerComponent, InteractUsingEvent>(OnAnalyzerDeposit, before: [typeof(ItemSlotsSystem)]);
        SubscribeLocalEvent<PlantSelectorModuleComponent, GetVerbsEvent<AlternativeVerb>>(OnModuleVerb);
        SubscribeLocalEvent<PlantAnalyzerComponent, GetVerbsEvent<AlternativeVerb>>(OnAnalyzerVerb);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_=>ProcessDeferred());
        SubscribeLocalEvent<PlantSelectorModuleComponent, ExaminedEvent>(OnRareStockExamined);
        SubscribeLocalEvent<RefillableSolutionComponent, GetVerbsEvent<AlternativeVerb>>(OnRareWithdrawVerb);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        ProcessDeferred();
    }

    /// <summary>Currently unreserved pure mutagen in exact hundredths, with no FixedPoint2 cap.</summary>
    public bool TryReadStoredExact(EntityUid module,out BigInteger storedCents)
    {
        storedCents=BigInteger.Zero;
        if (!_net.IsServer || !TryBuffer(module,out var buffer,out var snapshot))
            return false;
        if (_reserved.TryGetValue(module,out var held))
        {
            if (!ReferenceEquals(buffer,held.Buffer) ||
                held.Reservation.Disposition==SelectorEscrowDisposition.RecoveryRequired ||
                held.Reservation.Disposition==SelectorEscrowDisposition.Pending && !held.Reservation.IsCurrent)
                return false;
        }
        else if (snapshot.Escrow!=BigInteger.Zero)
            return false; // Saved orphan escrow must be restored before it can be used.
        storedCents=snapshot.Stored;
        return true;
    }

    public bool TryGetAvailable(EntityUid paymentSource,out BigInteger wholeSpendable)
    {
        wholeSpendable=BigInteger.Zero;
        if (!TryReadStoredExact(paymentSource,out var stock))
            return false;
        wholeSpendable=stock/100;
        return true;
    }

    public bool TryReserveExact(SelectorPaymentContext context,BigInteger units,
        [NotNullWhen(true)] out ISelectorDebitReservation? reservation)
    {
        reservation=null;
        if (!_net.IsServer || context.Source!=context.Module ||
            !ResolveModule(context.Host,out var module) || module!=context.Module ||
            _reserved.ContainsKey(module) || _moving.Contains(module) ||
            !TryBuffer(module,out var buffer,out _) ||
            !SelectorMutagenPhysical.TryPrepareReserve(buffer,units,out var before,out var after,out var sealedState))
            return false;

        bool Owned() => BufferOwned(module,buffer);
        bool Current() => IsLive(module) && IsLive(context.Host) &&
            ResolveModule(context.Host,out var actual) && actual==module;
        var held=new SelectorPhysicalReservation(module,units,buffer,before,after,sealedState,Current,Owned);
        // Pre-register lifetime and publication bookkeeping; assignments are the only debit.
        _reserved.Add(module,new(held,buffer));
        _dirtyModules.Add(module);
        if (!Owned() || !SelectorMutagenPhysical.TrySet(buffer,before,after))
        {
            _reserved.Remove(module);
            return false;
        }
        reservation=held;
        return true;
    }

    public bool TryDeposit(EntityUid user,EntityUid host,EntityUid heldContainer,out FixedPoint2 moved)
        => TryMove(user,host,heldContainer,true,null,out moved);

    public bool TryWithdraw(EntityUid user,EntityUid host,EntityUid heldContainer,out FixedPoint2 moved)
        => TryMove(user,host,heldContainer,false,null,out moved);

    private bool TryMove(EntityUid user,EntityUid host,EntityUid heldContainer,bool deposit,
        EntityUid? expectedModule,out FixedPoint2 moved)
    {
        moved=FixedPoint2.Zero;
        if (!_net.IsServer || !CanOperate(user,host,heldContainer) ||
            !ResolveModule(host,out var module) || expectedModule is { } expected && expected!=module ||
            _reserved.ContainsKey(module) || !_moving.Add(module))
            return false;
        try
        {
            var from=deposit?heldContainer:module;
            var to=deposit?module:heldContainer;
            var attempt=new SolutionTransferAttemptEvent(from,to);
            RaiseLocalEvent(from,ref attempt);
            if (attempt.CancelReason!=null)
                return false;
            RaiseLocalEvent(to,ref attempt);
            if (attempt.CancelReason!=null)
                return false;
            // Normal cancellation callbacks may move/delete/refill things. Revalidate exact host,
            // module and supported held container AFTER callbacks; only then prepare detached solutions.
            if (!CanOperate(user,host,heldContainer) || !ResolveModule(host,out var still) || still!=module ||
                !TryBuffer(module,out var buffer,out var snapshot) || snapshot.Escrow!=BigInteger.Zero ||
                !TryExternalSolution(heldContainer,deposit,out var external,out var transferLimit))
                return false;
            if (!SelectorMutagenPhysical.TryPrepareMove(buffer,external.Comp,deposit,transferLimit,ProtoMan,out var move) ||
                !StillHeld(user,host,heldContainer,module) || !ExternalOwned(heldContainer,external) ||
                !BufferOwned(module,buffer) || !IsLive(external.Owner) ||
                !TryComp<SolutionComponent>(external.Owner,out var component) || !ReferenceEquals(external.Comp,component))
                return false;
            // Allocate publication bookkeeping before two pure assignments. No callbacks are
            // allowed here; later publication cannot turn the move into a second transfer.
            _dirtyModules.Add(module);
            _dirtySolutions.Add(external.Owner);
            if (!move.TryApply(buffer,external.Comp))
                return false;
            moved=move.Amount;
            return true;
        }
        finally { _moving.Remove(module); }
    }

    private bool CanOperate(EntityUid user,EntityUid host,EntityUid heldContainer) =>
        user!=host && host!=heldContainer && IsLive(user) && IsLive(host) && IsLive(heldContainer) &&
        HasComp<ItemComponent>(heldContainer) && !HasComp<PlantSelectorModuleComponent>(heldContainer) &&
        _hands.IsHolding(user,heldContainer,out _) &&
        (!_containers.IsEntityInContainer(host) || _hands.IsHolding(user,host,out _)) &&
        _blocker.CanInteract(user,host) && _interaction.InRangeUnobstructed(user,host);

    // No action/solution access events after the final access check, just actual held/owner refs.
    private bool StillHeld(EntityUid user,EntityUid host,EntityUid heldContainer,EntityUid module) =>
        IsLive(user) && IsLive(host) && IsLive(heldContainer) &&
        _hands.IsHolding(user,heldContainer,out _) &&
        (!_containers.IsEntityInContainer(host) || _hands.IsHolding(user,host,out _)) &&
        ResolveModule(host,out var actual) && actual==module;

    private bool ExternalOwned(EntityUid owner,Entity<SolutionComponent> entity)
    {
        if (entity.Owner==owner)
            return true;
        return TryComp<ContainedSolutionComponent>(entity.Owner,out var relation) && relation.Container==owner &&
            _containers.TryGetContainer(owner,"solution@"+relation.ContainerName,out var raw) &&
            raw is ContainerSlot slot && slot.ContainedEntity==entity.Owner;
    }

    private bool TryExternalSolution(EntityUid container,bool deposit,out Entity<SolutionComponent> entity,
        out FixedPoint2? transferLimit)
    {
        entity=default; transferLimit=null;
        if (TryComp<SolutionTransferComponent>(container,out var transfer) &&
            (deposit ? !transfer.CanSend : !transfer.CanReceive)) return false;
        Entity<SolutionComponent>? found;
        Solution? solution;
        if (deposit)
        {
            if (TryComp<RefillableSolutionComponent>(container,out var refill) && refill.PreventTransferOut ||
                !_solutions.TryGetDrainableSolution(container,out found,out solution))
                return false;
        }
        else
        {
            if (!_solutions.TryGetRefillableSolution(container,out found,out solution))
                return false;
            if (TryComp<RefillableSolutionComponent>(container,out var refill))
                transferLimit=refill.MaxRefill;
        }
        if (found is not { } actual || solution is null ||
            !SelectorMutagenPhysical.IsPure(solution) || !IsLive(actual.Owner) ||
            !ReferenceEquals(actual.Comp.Solution,solution) || !ExternalOwned(container,actual))
            return false;
        entity=actual;
        return true;
    }

    private bool ResolveModule(EntityUid host,out EntityUid module)
    {
        module=EntityUid.Invalid;
        if (!IsLive(host)) return false;
        if (HasComp<PlantSelectorModuleComponent>(host))
        {
            module=host;
            return true;
        }
        if (!HasComp<PlantAnalyzerComponent>(host) ||
            !_slots.TryGetSlot(host,PlantSelectorModuleComponent.SlotId,out var slot) ||
            slot.Item is not { } installed || !IsLive(installed) || !HasComp<PlantSelectorModuleComponent>(installed))
            return false;
        module=installed;
        return true;
    }

    private bool TryBuffer(EntityUid module,[NotNullWhen(true)] out PlantSelectorBufferComponent? buffer,
        [NotNullWhen(true)] out SelectorStockSnapshot? snapshot)
    {
        buffer=null;
        snapshot=null;
        return IsLive(module) && HasComp<PlantSelectorModuleComponent>(module) &&
            TryComp(module,out buffer) && SelectorMutagenPhysical.TryRead(buffer,out snapshot);
    }

    private bool BufferOwned(EntityUid module,PlantSelectorBufferComponent buffer) =>
        IsLive(module) && HasComp<PlantSelectorModuleComponent>(module) &&
        TryComp<PlantSelectorBufferComponent>(module,out var current) && ReferenceEquals(current,buffer);

    private bool IsLive(EntityUid uid)=>uid.Valid&&!TerminatingOrDeleted(uid)&&!EntityManager.IsQueuedForDeletion(uid);

    private void OnModuleDeposit(Entity<PlantSelectorModuleComponent> ent,ref InteractUsingEvent args)=>OnDeposit(ent.Owner,args);
    private void OnAnalyzerDeposit(Entity<PlantAnalyzerComponent> ent,ref InteractUsingEvent args)=>OnDeposit(ent.Owner,args);
    private void OnDeposit(EntityUid host,InteractUsingEvent args)
    {
        if (args.Handled || !ResolveModule(host,out _) || !CanOperate(args.User,host,args.Used) ||
            !TryExternalSolution(args.Used,true,out var source,out _) || source.Comp.Solution.Volume.Value<=0)
            return; // Do not swallow scans, unrelated interactions, mixtures or empty vessels.
        args.Handled=true;
        var ok=TryDeposit(args.User,host,args.Used,out var moved);
        _popup.PopupEntity(ok?Loc.GetString("plant-selector-deposit-ok",("amount",moved)):
            Loc.GetString("plant-selector-deposit-unavailable"),host,args.User);
    }

    private void OnModuleVerb(Entity<PlantSelectorModuleComponent> ent,ref GetVerbsEvent<AlternativeVerb> args)=>OnVerb(ent.Owner,args);
    private void OnAnalyzerVerb(Entity<PlantAnalyzerComponent> ent,ref GetVerbsEvent<AlternativeVerb> args)=>OnVerb(ent.Owner,args);
    private void OnVerb(EntityUid host,GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Using is not { } container ||
            !CanOperate(args.User,host,container) || !ResolveModule(host,out var module) ||
            _reserved.ContainsKey(module) || !TryReadStoredExact(module,out var stored) || stored==BigInteger.Zero ||
            !TryExternalSolution(container,false,out var target,out _) || target.Comp.Solution.AvailableVolume.Value<=0)
            return;
        var user=args.User;
        args.Verbs.Add(new AlternativeVerb {
            Text=Loc.GetString("plant-selector-withdraw-verb"),
            Act=()=>{
                var ok=TryMove(user,host,container,false,module,out var moved);
                _popup.PopupEntity(ok?Loc.GetString("plant-selector-withdraw-ok",("amount",moved)):
                    Loc.GetString("plant-selector-withdraw-unavailable"),host,user);
            }
        });
    }

    private const string RareSolution = "selectorUniqueResources";

    private void OnRareStockExamined(Entity<PlantSelectorModuleComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !_solutions.TryGetSolution(ent.Owner, RareSolution, out _, out var stock))
            return;
        args.PushText(Loc.GetString("plant-selector-unique-stock-examine",
            ("aurelin", stock.GetTotalPrototypeQuantity("DLAurelin")),
            ("fangsap", stock.GetTotalPrototypeQuantity("DLFangsap")),
            ("bumanin", stock.GetTotalPrototypeQuantity("DLBumanin")),
            ("volume", stock.Volume), ("capacity", stock.MaxVolume)));
    }

    // A selector scans refillable hydroponics trays. Never make it a generic
    // SolutionTransfer source: that handler could pour the rare stock into soil
    // even after a successful scan. Returning the physical liquid is explicit.
    private void OnRareWithdrawVerb(Entity<RefillableSolutionComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Using is not { } module ||
            !TryRareWithdraw(args.User, module, ent.Owner, out _, out _, out _))
            return;
        var user = args.User;
        var target = ent.Owner;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("plant-selector-unique-withdraw-verb"),
            Act = () =>
            {
                if (!TryRareWithdraw(user, module, target, out var source, out var destination, out var amount))
                    return;
                // The ordinary native chemical transfer preserves exact physical
                // stock, including fractional remainders. There is deliberately no
                // mutation escrow, gene-state access, or mutagen-buffer access here.
                var moved = _transfer.Transfer(user, module, source, target, destination, amount);
                if (moved > FixedPoint2.Zero)
                    _popup.PopupEntity(Loc.GetString("plant-selector-unique-withdraw-ok", ("amount", moved)), module, user);
            }
        });
    }

    private bool TryRareWithdraw(EntityUid user, EntityUid module, EntityUid target,
        out Entity<SolutionComponent> source, out Entity<SolutionComponent> destination, out FixedPoint2 amount)
    {
        source = destination = default;
        amount = FixedPoint2.Zero;
        if (!_net.IsServer || !IsLive(user) || !IsLive(module) || !IsLive(target) || module == target ||
            !HasComp<PlantSelectorModuleComponent>(module) || _hands.GetActiveItem(user) != module ||
            !_blocker.CanUseHeldEntity(user, module) || !_blocker.CanInteract(user, target) ||
            !_interaction.InRangeAndAccessible(user, target) ||
            !HasComp<ItemComponent>(target) || HasComp<PlantSelectorModuleComponent>(target) ||
            !TryComp<SolutionTransferComponent>(target, out var transfer) || !transfer.CanReceive ||
            (_containers.IsEntityInContainer(target) && !_hands.IsHolding(user, target, out _)) ||
            !TryComp<RefillableSolutionComponent>(target, out var refill) ||
            !_solutions.TryGetSolution(module, RareSolution, out var moduleSolution, out var stock) ||
            !_solutions.TryGetRefillableSolution(target, out var targetSolution, out var receiving) ||
            !ExternalOwned(module, moduleSolution!.Value) || !ExternalOwned(target, targetSolution!.Value))
            return false;
        amount = FixedPoint2.Min(stock.Volume, receiving.AvailableVolume);
        if (refill.MaxRefill is { } limit)
            amount = FixedPoint2.Min(amount, limit);
        if (amount <= FixedPoint2.Zero)
            return false;
        source = moduleSolution.Value;
        destination = targetSolution.Value;
        return true;
    }

    private void ProcessDeferred()
    {
        if (!_net.IsServer || _updating ||
            _reserved.Count == 0 && _recoverOrphans.Count == 0 &&
            _dirtySolutions.Count == 0 && _dirtyModules.Count == 0)
            return;
        _updating=true;
        try
        {
            // Game-thread reservations are synchronous. A forgotten lease cannot survive a tick.
            foreach (var module in new List<EntityUid>(_reserved.Keys))
            {
                if (!_reserved.TryGetValue(module,out var held)) continue;
                if (held.Reservation.Disposition==SelectorEscrowDisposition.Pending)
                    held.Reservation.Dispose();
                if (held.Reservation.Disposition==SelectorEscrowDisposition.RecoveryRequired &&
                    IsLive(module) && !Recover(module))
                    continue; // Still physical escrow; block all other uses until recoverable.
                _reserved.Remove(module);
                _dirtyModules.Add(module);
            }
            foreach (var module in new List<EntityUid>(_recoverOrphans))
            {
                if (!IsLive(module) || !_reserved.ContainsKey(module) && Recover(module))
                    _recoverOrphans.Remove(module);
            }

            // Publication happens after physical atomics, may synchronously invoke engine callbacks.
            foreach (var uid in new List<EntityUid>(_dirtySolutions))
            {
                if (!IsLive(uid) || !TryComp<SolutionComponent>(uid,out var solution))
                { _dirtySolutions.Remove(uid); continue; }
                _dirtySolutions.Remove(uid); // A reentrant change can requeue the same UID.
                try { _solutions.UpdateChemicals((uid,solution),needsReactionsProcessing:false); }
                catch (Exception ex) { _dirtySolutions.Add(uid); Report(uid,ex); }
            }
            foreach (var module in new List<EntityUid>(_dirtyModules))
            {
                _dirtyModules.Remove(module);
                if (!IsLive(module)) continue;
                try { var ev=new SelectorStockChangedEvent(module); RaiseLocalEvent(module,ref ev); }
                catch (Exception ex) { _dirtyModules.Add(module); Report(module,ex); }
            }
        }
        finally { _updating=false; }
    }

    private bool Recover(EntityUid module)
    {
        if (!TryBuffer(module,out var buffer,out var snapshot))
            return false;
        if (snapshot.Escrow==BigInteger.Zero)
            return true;
        // Only the actual serialized escrow of this same module can be returned.
        _dirtyModules.Add(module);
        return SelectorMutagenPhysical.TryRecover(buffer);
    }

    private void Report(EntityUid uid,Exception ex)
    {
        if (_reported.Add(uid))
            Log.Error($"Selector stock publication will retry for {uid}: {ex}");
    }
}
