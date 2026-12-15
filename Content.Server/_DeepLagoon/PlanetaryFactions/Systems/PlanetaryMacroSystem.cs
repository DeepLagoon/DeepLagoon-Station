using System;
using Content.Server._DeepLagoon.PlanetaryFactions.Components;
using Content.Shared._DeepLagoon.PlanetaryFactions;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Shared.Timing;

namespace Content.Server._DeepLagoon.PlanetaryFactions.Systems;

/// <summary>
/// Offline macro-simulation of faction logistics: miners produce raw resources,
/// engineers refine them. Runs once per ten seconds per base and never touches
/// physical item entities (virtual stocks only).
/// </summary>
public sealed class PlanetaryMacroSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;

    private static readonly TimeSpan MacroInterval = TimeSpan.FromSeconds(10);
    private TimeSpan _nextMacroTime;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FactionEconomyComponent, MapInitEvent>(OnEconomyMapInit);
    }

    private void OnEconomyMapInit(EntityUid uid, FactionEconomyComponent comp, MapInitEvent args)
    {
        comp.NextUpdateTime = _timing.CurTime + comp.UpdateInterval;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        if (now < _nextMacroTime)
            return;
        _nextMacroTime = now + MacroInterval;

        var bases = EntityQueryEnumerator<FactionEconomyComponent, FactionBaseZoneComponent>();
        while (bases.MoveNext(out var hqUid, out var economy, out var zone))
        {
            var miners = 0;
            var engineers = 0;

            var workers = EntityQueryEnumerator<CivilianWorkerComponent>();
            while (workers.MoveNext(out var workerUid, out var worker))
            {
                if (worker.HomeBase != hqUid || !worker.SimulationEnabled)
                    continue;
                if (TryComp<MobStateComponent>(workerUid, out var mob) && mob.CurrentState == MobState.Dead)
                    continue;

                if (worker.Role == CivilianRole.Miner)
                    miners++;
                else if (worker.Role == CivilianRole.Engineer)
                    engineers++;
            }

            var capacity = Math.Max(1, zone.Tier);
            var yield = capacity * (1 + Math.Min(miners, 8));

            AddStock(economy, "Ore", yield * 2);
            AddStock(economy, "Steel", Math.Min(engineers, 8));

            if (engineers > 0 && economy.Stock.GetValueOrDefault("Ore") >= engineers)
            {
                AddStock(economy, "Ore", -engineers);
                AddStock(economy, "Steel", engineers * 2);
            }

            Dirty(hqUid, economy);
        }
    }

    private static void AddStock(FactionEconomyComponent economy, string resource, int amount)
    {
        if (amount == 0)
            return;

        economy.Stock.TryGetValue(resource, out var current);
        var max = economy.MaxStock.TryGetValue(resource, out var cap) ? cap : int.MaxValue;
        economy.Stock[resource] = Math.Clamp(current + amount, 0, Math.Max(0, max));
    }
}
