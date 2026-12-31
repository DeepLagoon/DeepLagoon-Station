using System.Collections.Generic;
using System;
using System.Linq;
using Content.Shared.Botany.Components;
using Content.Shared.FixedPoint;
using Robust.Shared.Serialization;
using Content.Shared.Botany.Selector.Effects;
using Content.Shared.Botany.Selector.Map;

namespace Content.Shared.Botany;

[Serializable, NetSerializable]
public enum PlantSelectorUiKey : byte { Key }

[Serializable, NetSerializable]
public sealed class SelectorOpenMessage(NetEntity target, uint geneRevision) : BoundUserInterfaceMessage
{
    public readonly NetEntity Target = target;
    public readonly uint GeneRevision = geneRevision;
}

[Serializable, NetSerializable]
public enum SelectorWireKind : byte { Root, Minor, Major, Keystone, Transition, Unique }

[Serializable, NetSerializable]
public readonly record struct SelectorNodeWire(string Id, SelectorWireKind Kind, int Arm, int Ring,
    int AngleTenths, int Radius, string? PropertyId, string? TargetSpeciesId, string Name, bool NameIsLocId,
    string Description, bool DescriptionIsLocId = false);

/// <summary>One reagent of the exact server-issued unique-node price, expressed in cents.</summary>
[Serializable, NetSerializable]
public readonly record struct SelectorUniquePriceWire(string NodeId, string ReagentId, int Cents);

[Serializable, NetSerializable]
public readonly record struct SelectorEdgeWire(string From, string To);

[Serializable, NetSerializable]
public readonly record struct SelectorStatsWire(double Yield, double Potency, double Maturation,
    double Production, double Lifespan, double Endurance, double? Water, double? Nutrients, double? Toxins,
    HarvestType? HarvestMode, bool Seedless, double? Freshness, double? Seeds,
    double? RecoveryMultiplier = null, double? TemperatureRangeK = null)
{
    public GamePlantStats ToStats() => new((decimal)Yield, (decimal)Potency, (decimal)Maturation, (decimal)Production,
        (decimal)Lifespan, (decimal)Endurance, (decimal?)Water, (decimal?)Nutrients, (decimal?)Toxins, HarvestMode,
        Seedless, (decimal?)Freshness, (decimal?)Seeds, (decimal?)RecoveryMultiplier, (decimal?)TemperatureRangeK);
}

[Serializable, NetSerializable]
public readonly record struct SelectorRecipeWire(string Id, FixedPoint2 Min, FixedPoint2 Max, float Divisor,
    bool Inherent, bool Food, SynthesisTerm[]? Terms = null, float ReferenceDivisor = 0)
{
    public static SelectorRecipeWire FromRecipe(RecipeEntry recipe) => new(recipe.Id, recipe.Quantity.Min, recipe.Quantity.Max, recipe.Quantity.PotencyDivisor, recipe.Quantity.Inherent, recipe.Food,
        recipe.Quantity.SynthesisTerms is { } terms ? (SynthesisTerm[])terms.Clone() : null, recipe.Quantity.SynthesisReferenceDivisor);

    public RecipeEntry ToRecipe() => new(Id, new PlantChemQuantity
        { Min = Min, Max = Max, PotencyDivisor = Divisor, Inherent = Inherent,
          SynthesisTerms = Terms is { } terms ? (SynthesisTerm[])terms.Clone() : null, SynthesisReferenceDivisor = ReferenceDivisor }, Food);
}

/// <summary>Wire DTO: no domain graph, raw server UID, dictionaries or BigInteger types on the network.</summary>
[Serializable, NetSerializable]
public sealed class BotanySelectorState : BoundUserInterfaceState
{
    public string SessionId = string.Empty;
    public NetEntity Target;
    public string RoundSeed = string.Empty;
    public string SpeciesId = string.Empty;
    public string Revision = string.Empty;
    public long StateVersion;
    public string? NameLocId;
    public SelectorNodeWire[] Nodes = [];
    public SelectorEdgeWire[] Edges = [];
    public string[] Owned = [];
    public bool? HarvestSingleOverride;
    public HarvestType? HarvestModeOverride;
    public SelectorStatsWire Baseline;
    public SelectorStatsWire Current;
    public SelectorRecipeWire[]? Recipe;
    public double? CurrentFoodTotal;
    public double? CurrentOtherTotal;
    public bool CurrentChemistryAllocationUnavailable;
    public int? PriorHarvests;
    public float? ReadyToxinLevel;
    public SelectorUniquePriceWire[] UniquePrices = [];
    public bool PaymentAvailable;
    public string? AvailableMutagen;
    // Exact backed stock in cents, invariant decimal integer string. Not limited by a
    // single FixedPoint2 vessel. Recipe input/output quantities remain FixedPoint2.
    public string? StoredMutagenCents;
    public bool CanPurchase;

    // Reconstruct from the actual server map, never regenerate the map client-side.
    public GenomeMap ToMap() => new(RoundSeed, SpeciesId,
        Nodes.Select(n => new GenomeNode(n.Id, (NodeKind)n.Kind,
            new MapPosition(n.Arm, n.Ring, n.AngleTenths, n.Radius), n.PropertyId, n.TargetSpeciesId)).ToList(),
        Edges.Select(e => new GenomeEdge(e.From, e.To)).ToList());
}

[Serializable, NetSerializable]
public sealed class SelectorPlanMessage(
    long requestId, string sessionId, NetEntity target, string roundSeed, string speciesId, string revision,
    string[] orderedPlan, string? pathTarget, string[] expectedOrderedPath, string expectedCost, bool confirm, long stateVersion = 0,
    bool executeImmediately = false)
    : BoundUserInterfaceMessage
{
    public long RequestId = requestId;
    public string SessionId = sessionId;
    public NetEntity Target = target;
    public string RoundSeed = roundSeed;
    public string SpeciesId = speciesId;
    public string Revision = revision;
    public string[] OrderedPlan = orderedPlan;
    public string? PathTarget = pathTarget;
    public string[] ExpectedOrderedPath = expectedOrderedPath;
    public string ExpectedCost = expectedCost;
    public bool Confirm = confirm;
    public long StateVersion = stateVersion;
    // Explicit study intent: exact whole plan, or exact current shortest path if PathTarget is set.
    public bool ExecuteImmediately = executeImmediately;
}

[Serializable, NetSerializable]
public readonly record struct SelectorStepWire(string NodeId, string Cost);

[Serializable, NetSerializable]
public sealed class SelectorQuoteMessage : BoundUserInterfaceMessage
{
    public long RequestId;
    public string SessionId = string.Empty;
    public NetEntity Target;
    public string RoundSeed = string.Empty;
    public string SpeciesId = string.Empty;
    public string Revision = string.Empty;
    // A quote is accepted only when the server holds a one-use pending transaction for this session.
    // Confirmation results are separate; success is authoritative only through the updated state.
    public bool Confirmation;
    public bool Committed;
    public bool Accepted;
    public string Error = string.Empty;
    public string Cost = "0";
    public SelectorStepWire[] Steps = [];
    public string[] NewOwned = [];
    public string? TargetSpeciesId;
    public bool ExpectedQuoteMatches;
    // Authoritative projection is not a committed or applied gameplay stat.
    public SelectorStatsWire? Projected;
    public double? ProjectedFoodTotal;
    public double? ProjectedOtherTotal;
    public string[] PendingEffects = [];
}

[Serializable, NetSerializable]
public sealed class SelectorUniqueStudyMessage(string session, long version, string revision, string node, string? reagent = null) : BoundUserInterfaceMessage
{
    public string Node = node;
    public string? Reagent = reagent;
    public string Session = session;
    public long Version = version;
    public string Revision = revision;
}
