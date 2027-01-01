using System;
using System.Numerics;
using Robust.Shared.GameObjects;

namespace Content.Server.Botany.Systems;

internal enum SelectorEscrowDisposition { Pending, Sealed, Refunded, RecoveryRequired }

/// <summary>Exact reversible escrow in the same server-owned serialized bluespace buffer.</summary>
internal sealed class SelectorPhysicalReservation : ISelectorDebitReservation
{
    private readonly PlantSelectorBufferComponent _buffer;
    private readonly SelectorStockSnapshot _before;
    private readonly SelectorStockSnapshot _reserved;
    private readonly SelectorStockSnapshot _sealed;
    private readonly Func<bool> _sourceStillCurrent;
    private readonly Func<bool> _componentStillOwned;

    public EntityUid PaymentSource { get; }
    public BigInteger ReservedUnits { get; }
    public SelectorEscrowDisposition Disposition { get; private set; }

    internal SelectorPhysicalReservation(EntityUid module, BigInteger units, PlantSelectorBufferComponent buffer,
        SelectorStockSnapshot before, SelectorStockSnapshot reserved, SelectorStockSnapshot sealedState,
        Func<bool> sourceStillCurrent, Func<bool> componentStillOwned)
    {
        PaymentSource = module;
        ReservedUnits = units;
        _buffer = buffer;
        _before = before;
        _reserved = reserved;
        _sealed = sealedState;
        _sourceStillCurrent = sourceStillCurrent;
        _componentStillOwned = componentStillOwned;
    }

    public bool IsCurrent
    {
        get
        {
            if (Disposition != SelectorEscrowDisposition.Pending)
                return false;
            try
            {
                return _sourceStillCurrent() && _componentStillOwned() && _reserved.Matches(_buffer);
            }
            catch { return false; }
        }
    }

    public bool TrySeal()
    {
        if (!IsCurrent || !SelectorMutagenPhysical.TrySet(_buffer, _reserved, _sealed))
            return false;
        // No callback, serialization, or computation during sealing: exact reserved material
        // is consumed once and its prepared zero escrow is published.
        Disposition = SelectorEscrowDisposition.Sealed;
        return true;
    }

    public void Dispose()
    {
        if (Disposition != SelectorEscrowDisposition.Pending)
            return;
        try
        {
            Disposition = _componentStillOwned() && SelectorMutagenPhysical.TrySet(_buffer, _reserved, _before)
                ? SelectorEscrowDisposition.Refunded : SelectorEscrowDisposition.RecoveryRequired;
        }
        catch { Disposition = SelectorEscrowDisposition.RecoveryRequired; }
        // If module was destroyed, its actual stored and reserved contents were lost. No
        // refund is created elsewhere. Otherwise, deferred recovery returns its own escrow.
    }
}
