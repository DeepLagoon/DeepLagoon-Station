using System;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Server._DeepLagoon.PlanetaryFactions.Events;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

public sealed class HqAdaptationSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<HqAdaptationComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(EntityUid uid, HqAdaptationComponent comp, MapInitEvent args)
    {
        comp.NextDecayTime = _timing.CurTime + comp.DecayInterval;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var q = EntityQueryEnumerator<HqAdaptationComponent>();
        while (q.MoveNext(out var uid, out var comp))
        {
            if (now < comp.NextDecayTime) continue;
            comp.NextDecayTime = now + comp.DecayInterval;
            comp.LongRangeThreatScore *= comp.DecayFactor;
            comp.CloseRangeThreatScore *= comp.DecayFactor;
            comp.StealthThreatScore *= comp.DecayFactor;
            comp.HeavyArmorThreatScore *= comp.DecayFactor;
            if (comp.LongRangeThreatScore < 0.05f) comp.LongRangeThreatScore = 0f;
            if (comp.CloseRangeThreatScore < 0.05f) comp.CloseRangeThreatScore = 0f;
            if (comp.StealthThreatScore < 0.05f) comp.StealthThreatScore = 0f;
            if (comp.HeavyArmorThreatScore < 0.05f) comp.HeavyArmorThreatScore = 0f;
            UpdateDoctrine(uid, comp);
            Dirty(uid, comp);
        }
    }

    public void ReportIncident(EntityUid hqUid, ThreatCounterType type, float amount, string description, HqAdaptationComponent? adaptation = null)
    {
        if (!Resolve(hqUid, ref adaptation, false)) return;
        switch (type)
        {
            case ThreatCounterType.LongRange: adaptation.LongRangeThreatScore += amount; break;
            case ThreatCounterType.CloseRange: adaptation.CloseRangeThreatScore += amount; break;
            case ThreatCounterType.Stealth: adaptation.StealthThreatScore += amount; break;
            case ThreatCounterType.HeavyArmor: adaptation.HeavyArmorThreatScore += amount; break;
        }
        adaptation.RecentIncidentLog.Add($"[{type}] +{amount:0.##}: {description}");
        var overflow = adaptation.RecentIncidentLog.Count - adaptation.MaxIncidentLogEntries;
        if (overflow > 0) adaptation.RecentIncidentLog.RemoveRange(0, overflow);
        UpdateDoctrine(hqUid, adaptation);
        Dirty(hqUid, adaptation);
    }

    public string GetDoctrineSuffix(EntityUid hqUid, HqAdaptationComponent? adaptation = null)
    {
        if (!Resolve(hqUid, ref adaptation, false)) return string.Empty;
        return adaptation.ActiveDoctrineSuffix;
    }

    private void UpdateDoctrine(EntityUid hqUid, HqAdaptationComponent comp)
    {
        var bestType = ThreatCounterType.LongRange;
        var bestScore = 0f;
        var found = false;
        void Eval(ThreatCounterType t, float score)
        {
            var threshold = comp.DoctrineThresholds.TryGetValue(t, out var th) ? th : comp.ActivationThreshold;
            if (score < threshold) return;
            if (!found || score > bestScore) { found = true; bestScore = score; bestType = t; }
        }
        Eval(ThreatCounterType.LongRange, comp.LongRangeThreatScore);
        Eval(ThreatCounterType.CloseRange, comp.CloseRangeThreatScore);
        Eval(ThreatCounterType.Stealth, comp.StealthThreatScore);
        Eval(ThreatCounterType.HeavyArmor, comp.HeavyArmorThreatScore);

        comp.ActiveDoctrineSuffix = found ? bestType switch
        {
            ThreatCounterType.LongRange => "_AntiSniper",
            ThreatCounterType.CloseRange => "_Breacher",
            ThreatCounterType.Stealth => "_Recon",
            ThreatCounterType.HeavyArmor => "_AntiArmor",
            _ => string.Empty,
        } : string.Empty;
    }
}
