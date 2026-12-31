using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Stacks;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Map;

namespace Content.Shared.Botany.Selector.Effects;

public static class SelectorFreshnessRules
{
    public static readonly decimal RawMinutes=120m;
    public static readonly TimeSpan RawDuration=TimeSpan.FromMinutes(120);
    public static readonly TimeSpan PreparedDuration=TimeSpan.FromMinutes(120);
    public static readonly TimeSpan CutDuration=TimeSpan.FromMinutes(45);

    private static readonly IReadOnlySet<EffectTarget> OtherTargets=
        new HashSet<EffectTarget>(Enum.GetValues<EffectTarget>().Where(t=>t!=EffectTarget.FreshnessMinutes));

    public static TimeSpan SlicedDuration(TimeSpan remaining)=>
        remaining<=TimeSpan.Zero ? TimeSpan.Zero : remaining<CutDuration ? remaining : CutDuration;

    public static bool TryDuration(decimal minutes,out TimeSpan duration)
    {
        duration=TimeSpan.Zero;
        if(minutes<=0m || minutes>TimeSpan.MaxValue.Ticks/(decimal)TimeSpan.TicksPerMinute)
            return false;
        duration=TimeSpan.FromTicks((long)Math.Round(minutes*TimeSpan.TicksPerMinute,MidpointRounding.ToEven));
        return duration>TimeSpan.Zero;
    }

    public static bool IsEnabled(RawFreshProduceComponent? marker) => marker is { Enabled: true };

    /// <summary>Only a guaranteed supported future harvest output gets a numeric plant forecast.
    /// SpawnGrownProduct ensures Produce and fills PlantProtoId before ProduceGrownEvent;
    /// an ordinary unharvested egg/honeycomb without that metadata is not made fresh.
    /// The server additionally checks its native Food component.</summary>
    public static bool IsSupportedRawPrototype(BotanySystem botany,EntProtoId product)=>
        botany.TryGetPlantComponent<RawFreshProduceComponent>(null,product,out var marker) && IsEnabled(marker) &&
        botany.TryGetPlantComponent<ItemComponent>(null,product,out _) &&
        !botany.TryGetPlantComponent<SeedComponent>(null,product,out _) &&
        !botany.TryGetPlantComponent<MobStateComponent>(null,product,out _) &&
        !botany.TryGetPlantComponent<StackComponent>(null,product,out _) &&
        !botany.TryGetPlantComponent<PerishableComponent>(null,product,out _) &&
        !botany.TryGetPlantComponent<RotIntoComponent>(null,product,out _) &&
        !botany.TryGetPlantComponent<ExpiredFoodComponent>(null,product,out _);

    public static bool TryEvaluate(GenomeMap map,string round,string species,IReadOnlyCollection<string> owned,
        decimal baseMinutes,out decimal minutes)
    {
        minutes=baseMinutes;
        if (baseMinutes<=0m || map.RoundSeed!=round || map.SpeciesId!=species || !owned.Contains("root"))
            return false;
        var byId=map.NodesById;
        foreach(var id in owned)
        {
            if(!byId.TryGetValue(id,out var node) || node.Kind==NodeKind.Transition)
                return false;
            if(node.Kind==NodeKind.Root) continue;
            if(node.PropertyId is null || !EffectCatalog.ById.TryGetValue(node.PropertyId,out var effect) ||
                effect.Kind!=node.Kind)
                return false;
            foreach(var term in effect.Terms.Where(t=>t.Target==EffectTarget.FreshnessMinutes))
                if(term.NeedsGameplayHook || term.When!=Condition.Always || term.Value<0m ||
                    term.Operation is not (EffectOp.Add or EffectOp.Multiply))
                    return false;
        }
        try
        {
            var sample=new GenomeBaseSample(species,0m,0m,1m,1m,1m,0m,0m,0m,0m,0m,baseMinutes,0m,true);
            var evaluated=GenomeEvaluator.Evaluate(sample,map,LearnedGenome.ForMap(map,owned),0,
                new NativeGenomeProfile(_=>(0m,0m),OtherTargets,false));
            if(evaluated.IgnoredStaleSelection || !TryDuration(evaluated.Stats.FreshnessMinutes,out _))
                return false;
            minutes=evaluated.Stats.FreshnessMinutes;
            return true;
        }
        // The pure numeric projection may reject an unrepresentable result; never mutate food.
        catch(Exception){return false;}
    }
}
