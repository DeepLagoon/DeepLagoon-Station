using System;
using System.Collections.Generic;
using System.Numerics;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Events;
using Content.Shared.Botany.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server.Botany.Systems;

public sealed partial class PlantSelectorTransitionSystem
{
    [Dependency] private SelectorTrayFieldsSystem _trayFields = default!;

    private readonly List<TrayWork> _trayWork = new();
    private readonly List<(EntityUid Tray, EntityUid Candidate)> _abandonedTray = new();
    private readonly record struct Lifecycle(int Age, float Health, TimeSpan LastCycle, TimeSpan NextUpdate)
    {
        public static Lifecycle Read(PlantHolderComponent holder) =>
            new(holder.Age,holder.Health,holder.LastCycle,holder.NextUpdate);
    }
    private sealed record TrayWork(EntityUid Tray, PlantTrayComponent TrayComponent, EntityUid Old,
        EntityUid Candidate, PlantHolderComponent Holder, EntProtoId Species, TrayStageLease Lease)
    {
        public bool Published;
        public bool EventRaised;
        public bool Reported;
    }

    private bool TryStageTray(SelectorPurchaseView view,string targetSpeciesId,out ISelectorStagedMutation? staged)
    {
        staged=null;
        if (!TryResolve(view,out var specimen,out _,out _,out var isSeed) || isSeed ||
            Preflight(view,targetSpeciesId)!=SelectorSpeciesPreflightError.None ||
            !_plant.TryGetTray(specimen,out var tray) || !TryComp<PlantHolderComponent>(specimen,out var oldHolder))
            return false;
        var source = Lifecycle.Read(oldHolder);
        try
        {
            // Build actual target prototype as a second, non-current tray child. All initialization,
            // transform, MapInit and rendering lifecycle callbacks are BEFORE any reagent debit.
            var candidate = EntityManager.CreateEntityUninitialized(targetSpeciesId,new EntityCoordinates(tray.Owner,Vector2.Zero));
            _abandonedTray.Add((tray.Owner,candidate));
            var holder = Comp<PlantHolderComponent>(candidate);
            holder.NextUpdate = TimeSpan.MaxValue; // Not an occupant; cannot tick while staged.
            EntityManager.InitializeAndStartEntity(candidate,Transform(tray.Owner).MapID);
            _ordinaryMutation.ApplySpeciesTransitionGenetics(specimen, new EntProtoId(view.Map.SpeciesId),
                candidate, new EntProtoId(targetSpeciesId));
            if (!IsLive(candidate) || Transform(candidate).ParentUid!=tray.Owner ||
                MetaData(candidate).EntityPrototype?.ID!=targetSpeciesId || !TryComp<PlantComponent>(candidate,out var genes) ||
                !TryComp<PlantHolderComponent>(candidate,out var actualHolder) || !ReferenceEquals(holder,actualHolder) ||
                !TryComp<PlantTrayComponent>(tray.Owner,out var actualTray) || !ReferenceEquals(actualTray,tray.Comp) ||
                Lifecycle.Read(oldHolder)!=source || !TryResolve(view,out var current,out _,out _,out var nowSeed) || nowSeed || current!=specimen)
                return false;

            // Native species change retains chronological age and refills health at planting.
            // Paid selection preserves ordinary acquired genes, but resets
            // readiness and buildup. Do not copy the old holder's runtime state.
            holder.Age=source.Age;
            holder.Health=genes.Endurance;
            holder.LastCycle=source.LastCycle;
            holder.LastHarvest=source.Age;
            holder.ReadyForHarvest=false;
            holder.NextUpdate=TimeSpan.MaxValue;
            var prepared = Lifecycle.Read(holder);
            bool Current() => IsLive(candidate) && Transform(candidate).ParentUid==tray.Owner &&
                MetaData(candidate).EntityPrototype?.ID==targetSpeciesId && !HasComp<PlantSelectorStateComponent>(candidate) &&
                TryComp<PlantHolderComponent>(candidate,out var c) && ReferenceEquals(c,holder) && Lifecycle.Read(c)==prepared &&
                TryComp<PlantTrayComponent>(tray.Owner,out var t) && ReferenceEquals(t,tray.Comp) && t.PlantEntity==specimen &&
                TryComp<PlantHolderComponent>(specimen,out var old) && ReferenceEquals(old,oldHolder) && Lifecycle.Read(old)==source &&
                TryResolve(view,out var now,out _,out _,out var seed) && !seed && now==specimen &&
                Preflight(view,targetSpeciesId)==SelectorSpeciesPreflightError.None;
            bool Apply() => _trayFields.TryCompareExchange(tray.Owner,tray.Comp,specimen,oldHolder,source.NextUpdate,
                candidate,holder,TimeSpan.MaxValue,TimeSpan.MaxValue,source.NextUpdate);
            bool Rollback() => _trayFields.TryCompareExchange(tray.Owner,tray.Comp,candidate,holder,source.NextUpdate,
                specimen,oldHolder,TimeSpan.MaxValue,TimeSpan.MaxValue,source.NextUpdate);
            var lease=new TrayStageLease(Current,Apply,Rollback);
            _trayWork.Add(new(tray.Owner,tray.Comp,specimen,candidate,holder,new EntProtoId(targetSpeciesId),lease));
            _abandonedTray.Remove((tray.Owner,candidate));
            staged=lease;
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Selector living species staging failed for {specimen}: {ex}");
            return false;
        }
    }

    private void DrainTrayWork(bool expireUnfinished)
    {
        for (var i=_trayWork.Count-1;i>=0;i--)
        {
            var work=_trayWork[i];
            var lease=work.Lease;
            if (!lease.Sealed && !lease.Disposed)
            {
                if (!expireUnfinished) continue;
                lease.Dispose();
            }
            if (lease.RollbackFailed && !work.Reported)
            {
                work.Reported=true;
                Log.Error($"Selector tray rollback found externally changed tray {work.Tray}; active plant preserved.");
            }
            if (lease.Sealed)
            {
                if (!PublishTray(work)) continue;
                if (!CleanupTrayPlant(work.Tray,work.Old)) continue;
            }
            else if (!CleanupTrayPlant(work.Tray,work.Candidate)) continue;
            _trayWork.RemoveAt(i);
        }
        if (!expireUnfinished) return;
        for (var i=_abandonedTray.Count-1;i>=0;i--)
        {
            var entry=_abandonedTray[i];
            if (CleanupTrayPlant(entry.Tray,entry.Candidate)) _abandonedTray.RemoveAt(i);
        }
    }

    private bool PublishTray(TrayWork work)
    {
        if (work.Published) return true;
        if (!IsLive(work.Tray) || !IsLive(work.Candidate) ||
            !TryComp<PlantTrayComponent>(work.Tray,out var tray) || !ReferenceEquals(tray,work.TrayComponent) ||
            tray.PlantEntity!=work.Candidate || Transform(work.Candidate).ParentUid!=work.Tray)
            return work.Published=true; // Already removed/superseded; never republish a stale target.
        try
        {
            _trayFields.Publish(work.Tray,work.TrayComponent,work.Candidate,work.Holder);
            // Old pending harvest remains with the old plant and is deleted, not reassigned to
            // the new species. The notification retargets the analyzer/selector after payment.
            if (!work.EventRaised)
            {
                work.EventRaised=true; // Never replay a possibly partially handled global event.
                var changed=new PlantSpeciesChangedEvent(work.Old,work.Candidate,work.Species,PreservePendingHarvest:false);
                RaiseLocalEvent(ref changed);
            }
            return work.Published=true;
        }
        catch (Exception ex)
        {
            if (!work.Reported)
            {
                work.Reported=true;
                Log.Error($"Selector tray publication failed for {work.Tray}; already sealed: {ex}");
            }
            return false;
        }
    }

    private bool CleanupTrayPlant(EntityUid tray,EntityUid plant)
    {
        if (!IsLive(plant)) return true;
        if (IsLive(tray) && TryComp<PlantTrayComponent>(tray,out var current) && current.PlantEntity==plant)
            return true; // Never delete the current occupant.
        var parent=Transform(plant).ParentUid;
        if (parent.Valid && parent!=tray) return true; // An external mechanism legitimately moved it.
        try { QueueDel(plant); return true; }
        catch (Exception ex)
        {
            Log.Error($"Selector tray plant cleanup failed for {plant}: {ex}");
            return !IsLive(plant);
        }
    }

    private sealed class TrayStageLease(Func<bool> current,Func<bool> apply,Func<bool> rollback) : ISelectorStagedMutation
    {
        public bool Applied { get; private set; }
        public bool Sealed { get; private set; }
        public bool Disposed { get; private set; }
        public bool RollbackFailed { get; private set; }
        public bool IsCurrent()
        {
            if (Applied || Sealed || Disposed) return false;
            try { return current(); } catch { return false; }
        }
        public bool TryApply()
        {
            if (!IsCurrent()) return false;
            try { Applied=apply(); return Applied; } catch { return false; }
        }
        public void Seal() { if (Applied && !Disposed) Sealed=true; }
        public void Dispose()
        {
            if (Disposed) return;
            Disposed=true;
            if (!Applied || Sealed) return;
            try { RollbackFailed=!rollback(); } catch { RollbackFailed=true; }
        }
    }
}
