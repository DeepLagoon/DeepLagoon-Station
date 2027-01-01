using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Server.Nutrition.Components;
using Content.Shared.Botany.Components;
using Content.Shared.Botany.Systems;
using Content.Shared.GameTicking;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Prototypes;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.Server.Botany.Systems;

/// <summary>Shared map per concrete plant prototype and round. The sample's own learned nodes
/// are not part of this system; never trust a client-supplied species or round seed.</summary>
public sealed partial class PlantSelectorMapSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private BotanySystem _botany = default!;
    private SelectorUniqueRound? _unique;
    private GenomeRoundCache? _round;
    private string _roundSeed = Guid.NewGuid().ToString("N");

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => BeginRound(Guid.NewGuid().ToString("N")));
    }

    internal void BeginRound(string seed)
    {
        _unique = null;
        _round = null;
        _roundSeed = seed;
    }

    /// <summary>Resolve species from the actual server-owned plant genetics before calling this.
    /// Prototype hot reloads are intentionally picked up only in the next round.</summary>
    public bool TryGetMap(string speciesId, [NotNullWhen(true)] out GenomeMap? map)
    {
        map = null;
        if (!(_round ??= BuildRound()).TryGet(speciesId, out var ordinary))
            return false;
        map = _unique!.Map(ordinary);
        return true;
    }

    internal SelectorUniqueQuote? QuoteUnique(SelectorPurchaseView view, SelectorPurchaseRequest request)
        => _unique?.Quote(view, request);

    private GenomeRoundCache BuildRound()
    {
        var species = new List<string>();
        var transitions = new List<SpeciesTransition>();
        // Entire freshness-bearing definitions are excluded on unsupported outputs, not just
        // their freshness terms (otherwise fragile would be an unearned chemistry bonus).
        var freshnessEffects = EffectCatalog.All.Where(effect => effect.Terms.Any(term =>
            term.Target == EffectTarget.FreshnessMinutes)).Select(effect => effect.Id).ToHashSet(StringComparer.Ordinal);
        var excludedBySpecies = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var proto in _prototypes.EnumeratePrototypes<EntityPrototype>())
        {
            if (proto.Abstract || !proto.TryComp<PlantDataComponent>(out var data, Factory))
                continue;
            species.Add(proto.ID);
            if (data.ProductPrototypes.Count == 0 || !data.ProductPrototypes.All(IsSupportedFreshProduct))
                excludedBySpecies.Add(proto.ID, freshnessEffects);
            foreach (var target in data.MutationPrototypes)
                transitions.Add(new(proto.ID, target.Id));
        }
        _unique = new(_prototypes.EnumeratePrototypes<SelectorUniqueRulePrototype>(),
            (id, _) => id == "*" || species.Contains(id),
            id => _prototypes.TryIndex<Content.Shared.Chemistry.Reagent.ReagentPrototype>(id, out var reagent) && !reagent.Abstract);
        return new(_roundSeed, species, transitions, EffectCatalog.GeneratorProperties, excludedBySpecies);
    }

    private bool IsSupportedFreshProduct(EntProtoId product) =>
        _prototypes.TryIndex(product, out var prototype) && !prototype.Abstract &&
        prototype.HasComp<FoodComponent>(Factory) && SelectorFreshnessRules.IsSupportedRawPrototype(_botany, product);
}
