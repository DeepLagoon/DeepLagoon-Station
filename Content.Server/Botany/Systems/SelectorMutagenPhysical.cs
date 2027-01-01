using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using Content.Shared.Chemistry.Components;
using Content.Shared.FixedPoint;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager.Attributes;

namespace Content.Server.Botany.Systems;

/// <summary>Server-owned bluespace storage of only pure, data-less UnstableMutagen.
/// Values are decimal strings for native map serialization without FixedPoint2's int cap.
/// Each cent originates in an actual drained solution; the only outputs are paid escrow,
/// physical solution withdrawal, or loss of the module. Never a source of free reagent.</summary>
[RegisterComponent]
public sealed partial class PlantSelectorBufferComponent : Component
{
    [DataField("stockCents")] internal string StockCents = "0";
    [DataField("escrowCents")] internal string EscrowCents = "0";
}

internal sealed record SelectorStockSnapshot(BigInteger Stored, BigInteger Escrow,
    string StoredText, string EscrowText)
{
    internal static SelectorStockSnapshot Create(BigInteger stored, BigInteger escrow) =>
        new(stored, escrow, stored.ToString(CultureInfo.InvariantCulture), escrow.ToString(CultureInfo.InvariantCulture));

    internal bool Matches(PlantSelectorBufferComponent buffer) =>
        buffer.StockCents == StoredText && buffer.EscrowCents == EscrowText;
}

/// <summary>Prepared physical transfer between a bounded native vessel and the sealed buffer.
/// No engine callback between the guarded source/destination compare and the field assignments.</summary>
internal sealed record SelectorMutagenMove(SelectorStockSnapshot Before, SelectorStockSnapshot After,
    Solution ExternalBefore, Solution ExternalAfter, FixedPoint2 Amount,
    int ExternalBeforeCents, int ExternalAfterCents, FixedPoint2 Capacity,
    float Temperature, bool CanReact)
{
    internal bool TryApply(PlantSelectorBufferComponent buffer, SolutionComponent external)
    {
        if (!Before.Matches(buffer) || !ReferenceEquals(external.Solution, ExternalBefore) ||
            !SelectorMutagenPhysical.IsPure(ExternalBefore) || !SelectorMutagenPhysical.IsPure(ExternalAfter) ||
            ExternalBefore.Volume.Value != ExternalBeforeCents || ExternalAfter.Volume.Value != ExternalAfterCents ||
            ExternalBefore.MaxVolume != Capacity || ExternalAfter.MaxVolume != Capacity ||
            ExternalBefore.Temperature != Temperature || ExternalBefore.CanReact != CanReact ||
            ExternalAfter.Volume > Capacity ||
            Before.Escrow != BigInteger.Zero || After.Escrow != BigInteger.Zero ||
            Before.Stored + ExternalBeforeCents != After.Stored + ExternalAfterCents)
            return false;

        // Both result values are prepared (including decimal serialization), not calculated
        // in the critical section. Setting fields invokes no chemical or world events.
        external.Solution = ExternalAfter;
        buffer.StockCents = After.StoredText;
        buffer.EscrowCents = After.EscrowText;
        return true;
    }
}

internal static class SelectorMutagenPhysical
{
    internal const string Reagent = "UnstableMutagen";

    internal static bool IsPure(Solution solution)
    {
        if (solution.Volume.Value < 0)
            return false;
        if (solution.Volume.Value == 0)
            return solution.Contents.Count == 0;
        if (solution.Contents.Count != 1)
            return false;
        var reagent = solution.Contents[0];
        return reagent.Reagent.Prototype.Id == Reagent &&
            (reagent.Reagent.Data == null || reagent.Reagent.Data.Count == 0) &&
            reagent.Quantity == solution.Volume;
    }

    private static bool Parse(string text, out BigInteger amount) =>
        BigInteger.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out amount) &&
        amount >= BigInteger.Zero && amount.ToString(CultureInfo.InvariantCulture) == text;

    internal static bool TryRead(PlantSelectorBufferComponent buffer,
        [NotNullWhen(true)] out SelectorStockSnapshot? snapshot)
    {
        snapshot = null;
        if (!Parse(buffer.StockCents, out var stored) || !Parse(buffer.EscrowCents, out var escrow))
            return false;
        snapshot = new(stored, escrow, buffer.StockCents, buffer.EscrowCents);
        return true;
    }

    internal static bool TrySet(PlantSelectorBufferComponent buffer,
        SelectorStockSnapshot before, SelectorStockSnapshot after)
    {
        if (!before.Matches(buffer))
            return false;
        buffer.StockCents = after.StoredText;
        buffer.EscrowCents = after.EscrowText;
        return true;
    }

    internal static bool TryRecover(PlantSelectorBufferComponent buffer)
    {
        if (!TryRead(buffer, out var before))
            return false;
        if (before.Escrow == BigInteger.Zero)
            return true;
        // An interrupted save contains actual reserved material, not a payment promise.
        return TrySet(buffer, before, SelectorStockSnapshot.Create(before.Stored + before.Escrow, BigInteger.Zero));
    }

    internal static bool TryPrepareReserve(PlantSelectorBufferComponent buffer, BigInteger units,
        [NotNullWhen(true)] out SelectorStockSnapshot? before,
        [NotNullWhen(true)] out SelectorStockSnapshot? after,
        [NotNullWhen(true)] out SelectorStockSnapshot? sealedState)
    {
        before = null;
        after = null;
        sealedState = null;
        if (units <= BigInteger.Zero || !TryRead(buffer, out var initial) ||
            initial.Escrow != BigInteger.Zero)
            return false;
        var cents = units * 100;
        if (initial.Stored < cents)
            return false;
        before = initial;
        after = SelectorStockSnapshot.Create(initial.Stored - cents, cents);
        sealedState = SelectorStockSnapshot.Create(after.Stored, BigInteger.Zero);
        return true;
    }

    internal static bool TryPrepareMove(PlantSelectorBufferComponent buffer, SolutionComponent external,
        bool deposit, FixedPoint2? withdrawalLimit, IPrototypeManager? prototypes,
        [NotNullWhen(true)] out SelectorMutagenMove? move)
    {
        move = null;
        if (!TryRead(buffer, out var before) || before.Escrow != BigInteger.Zero)
            return false;
        var solution = external.Solution;
        if (!IsPure(solution) || solution.Volume > solution.MaxVolume ||
            solution.MaxVolume.Value <= 0 || !float.IsFinite(solution.Temperature))
            return false;
        var capacity = solution.MaxVolume;
        var externalCents = solution.Volume.Value;
        var amountCents = deposit
            ? new BigInteger(externalCents)
            : BigInteger.Min(before.Stored, (long)capacity.Value - externalCents);
        if (!deposit && withdrawalLimit is { } limit)
            amountCents = BigInteger.Min(amountCents, limit.Value);
        if (amountCents <= BigInteger.Zero || amountCents > int.MaxValue)
            return false;
        var amount = FixedPoint2.FromCents((int)amountCents);
        try
        {
            // The empty vessel's content is unambiguous. Construct a native empty-target
            // solution with its exact metadata instead of cloning an empty heat cache.
            var detached = !deposit && externalCents == 0
                ? new Solution(Reagent, amount)
                {
                    MaxVolume = capacity, Temperature = solution.Temperature,
                    CanReact = solution.CanReact, Name = solution.Name
                }
                : solution.Clone();
            var newStock = deposit ? before.Stored + amountCents : before.Stored - amountCents;
            if (deposit)
            {
                var removed = detached.SplitSolution(amount);
                if (!IsPure(removed) || removed.Volume != amount)
                    return false;
            }
            else if (externalCents != 0)
            {
                // Buffer stores quantity of a single defined reagent only; restore this exact
                // amount at the receiving vessel temperature (no reaction/heat side effect).
                var payload = new Solution(Reagent, amount) { Temperature = detached.Temperature };
                detached.AddSolution(payload, prototypes);
            }
            var expected = deposit ? (long)externalCents - amount.Value : (long)externalCents + amount.Value;
            if (newStock < BigInteger.Zero || !IsPure(detached) || detached.Volume.Value != expected ||
                detached.Volume > capacity || detached.MaxVolume != capacity)
                return false;
            var after = SelectorStockSnapshot.Create(newStock, BigInteger.Zero);
            move = new(before, after, solution, detached, amount, externalCents,
                (int)expected, capacity, solution.Temperature, solution.CanReact);
            return true;
        }
        catch
        {
            // Preparation only touched detached values, never stock or the real vessel.
            return false;
        }
    }
}
