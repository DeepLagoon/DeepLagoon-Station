using System;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Content.Shared.Construction;
using Content.Shared.Interaction;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class BaseConstructionSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ConstructionPhaseComponent, InteractUsingEvent>(OnInteractUsing);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;

        var q = EntityQueryEnumerator<BaseConstructionManagerComponent, PlanetFactionComponent>();
        while (q.MoveNext(out var hqUid, out var mgr, out var faction))
        {
            if (now < mgr.NextProcessTime)
                continue;
            mgr.NextProcessTime = now + mgr.ProcessInterval;
            Dirty(hqUid, mgr);

            ProcessConstructionQueue(hqUid, mgr, faction);
        }

        var workers = EntityQueryEnumerator<CivilianWorkerComponent, TransformComponent>();
        while (workers.MoveNext(out var uid, out var worker, out var xform))
        {
            if (!worker.SimulationEnabled || now < worker.NextWorkTime)
                continue;
            worker.NextWorkTime = now + worker.WorkInterval;
            Dirty(uid, worker);

            if (worker.Role == CivilianRole.Engineer)
                TryEngineerWork(uid, worker, xform);
        }
    }

    private void ProcessConstructionQueue(EntityUid hqUid, BaseConstructionManagerComponent mgr, PlanetFactionComponent faction)
    {
        mgr.BuildQueue.RemoveAll(e => !Exists(e));

        // Register damaged/construction entities near base as work items.
        var constructions = EntityQueryEnumerator<ConstructionPhaseComponent, TransformComponent>();
        while (constructions.MoveNext(out var uid, out var phase, out var xform))
        {
            if (phase.Phase == ConstructionPhase.Completed)
                continue;
            if (!IsSameFaction(uid, faction.FactionId) && !IsNearHq(xform, hqUid, mgr.BaseRadius))
                continue;
            if (!mgr.BuildQueue.Contains(uid))
                mgr.BuildQueue.Add(uid);
        }

        var active = 0;
        foreach (var uid in mgr.BuildQueue)
        {
            if (!TryComp<ConstructionPhaseComponent>(uid, out var phase))
                continue;
            if (phase.Phase == ConstructionPhase.Completed)
                continue;

            if (phase.Phase == ConstructionPhase.Damaged || phase.Phase == ConstructionPhase.Blueprint)
            {
                if (active >= mgr.MaxActiveScaffolds)
                    continue;

                if (TryStartScaffold(uid, phase, hqUid))
                    active++;
            }
            else if (phase.Phase == ConstructionPhase.Scaffold)
            {
                active++;
                // Passive progress when economy has resources; represents workers/material flow.
                if (TryConsumeBuildResources(hqUid, phase, 1))
                {
                    phase.BuildWorkProgress += 1f;
                    Dirty(uid, phase);
                }

                TryComplete(uid, phase);
            }
        }
    }

    private bool TryStartScaffold(EntityUid uid, ConstructionPhaseComponent phase, EntityUid hqUid)
    {
        if (phase.ScaffoldPrototype == null)
        {
            // No scaffold prototype: progress directly.
            phase.Phase = ConstructionPhase.Scaffold;
            Dirty(uid, phase);
            return true;
        }

        if (!TryConsumeBuildResources(hqUid, phase, 1))
            return false;

        var xform = Transform(uid);
        var scaffold = Spawn(phase.ScaffoldPrototype.Value, xform.Coordinates);
        var sc = EnsureComp<ConstructionScaffoldComponent>(scaffold);
        sc.OwnerConstruction = uid;
        Dirty(scaffold, sc);

        phase.Phase = ConstructionPhase.Scaffold;
        Dirty(uid, phase);
        return true;
    }

    private void OnInteractUsing(EntityUid uid, ConstructionPhaseComponent phase, InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        // Any active interaction counts as construction work (tool/welding handled by other systems; this is a fallback).
        phase.BuildWorkProgress += 2f;
        Dirty(uid, phase);
        TryComplete(uid, phase);
        args.Handled = true;
    }

    private void TryEngineerWork(EntityUid workerUid, CivilianWorkerComponent worker, TransformComponent xform)
    {
        if (worker.HomeBase == null || !Exists(worker.HomeBase.Value))
            return;
        if (!TryComp<BaseConstructionManagerComponent>(worker.HomeBase.Value, out var mgr))
            return;

        foreach (var target in mgr.BuildQueue)
        {
            if (!Exists(target) || !TryComp<ConstructionPhaseComponent>(target, out var phase))
                continue;
            if (phase.Phase != ConstructionPhase.Scaffold)
                continue;
            if (!TryComp<TransformComponent>(target, out var tx) || tx.MapID != xform.MapID)
                continue;
            if ((_transform.GetWorldPosition(tx) - _transform.GetWorldPosition(xform)).Length() > 2.5f)
                continue;

            phase.BuildWorkProgress += 2f;
            Dirty(target, phase);
            TryComplete(target, phase);
            worker.CurrentTaskTarget = target;
            Dirty(workerUid, worker);
            return;
        }
    }

    private bool TryConsumeBuildResources(EntityUid hqUid, ConstructionPhaseComponent phase, int units)
    {
        if (!TryComp<FactionEconomyComponent>(hqUid, out var econ))
            return true; // no economy = free build fallback

        if (phase.RequiredResources.Count == 0)
            return true;

        foreach (var (res, needed) in phase.RequiredResources)
        {
            var delivered = phase.DeliveredResources.TryGetValue(res, out var d) ? d : 0;
            if (delivered >= needed)
                continue;
            econ.Stock.TryGetValue(res, out var have);
            if (have < units)
                return false;
        }

        foreach (var (res, needed) in phase.RequiredResources)
        {
            var delivered = phase.DeliveredResources.TryGetValue(res, out var d) ? d : 0;
            if (delivered >= needed)
                continue;
            var take = Math.Min(units, needed - delivered);
            econ.Stock[res] = Math.Max(0, econ.Stock.GetValueOrDefault(res) - take);
            phase.DeliveredResources[res] = delivered + take;
        }

        Dirty(hqUid, econ);
        return true;
    }

    private void TryComplete(EntityUid uid, ConstructionPhaseComponent phase)
    {
        if (phase.BuildWorkProgress < phase.BuildWorkRequired)
            return;

        if (phase.TargetPrototype != null)
        {
            var xform = Transform(uid);
            var finished = Spawn(phase.TargetPrototype.Value, xform.Coordinates);
            if (TryComp<PlanetFactionComponent>(uid, out var srcFaction))
            {
                var dst = EnsureComp<PlanetFactionComponent>(finished);
                dst.FactionId = srcFaction.FactionId;
                dst.Headquarters = srcFaction.Headquarters;
            }
            QueueDel(uid);
            return;
        }

        phase.Phase = ConstructionPhase.Completed;
        Dirty(uid, phase);
    }

    private bool IsSameFaction(EntityUid uid, string factionId)
    {
        return TryComp<PlanetFactionComponent>(uid, out var f) && f.FactionId == factionId;
    }

    private bool IsNearHq(TransformComponent xform, EntityUid hqUid, float radius)
    {
        if (!TryComp<TransformComponent>(hqUid, out var hqXform) || hqXform.MapID != xform.MapID)
            return false;
        return (_transform.GetWorldPosition(hqXform) - _transform.GetWorldPosition(xform)).Length() <= radius;
    }
}
