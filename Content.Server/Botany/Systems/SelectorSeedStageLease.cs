using System;
using Content.Shared.Botany.Systems;
namespace Content.Server.Botany.Systems;

/// <summary>Single game-thread logical swap lease. The owner tracks it before escrow.
/// Finishing flags schedule later engine cleanup; Seal never invokes an engine API.</summary>
internal sealed class SelectorSeedStageLease : ISelectorStagedMutation
{
    private readonly Func<bool> _current;
    private readonly Func<SelectorSeedFieldState,SelectorSeedFieldState,bool> _compareExchange;
    public SelectorSeedFieldState Before { get; }
    public SelectorSeedFieldState After { get; }
    public bool Applied { get; private set; }
    public bool Sealed { get; private set; }
    public bool Disposed { get; private set; }
    public bool RollbackFailed { get; private set; }

    public SelectorSeedStageLease(SelectorSeedFieldState before, SelectorSeedFieldState after,
        Func<bool> current, Func<SelectorSeedFieldState,SelectorSeedFieldState,bool> compareExchange)
    {
        Before=before; After=after; _current=current; _compareExchange=compareExchange;
    }

    public bool IsCurrent()
    {
        if (Applied || Sealed || Disposed)
            return false;
        try { return _current(); }
        catch { return false; } // Read-only validation failure.
    }
    public bool TryApply()
    {
        if (!IsCurrent())
            return false;
        // Backend is the known pure SeedComponent field CAS, never an entity mutation callback.
        try
        {
            if (!_compareExchange(Before, After))
                return false;
        }
        catch
        {
            // The concrete backend only reads then directly assigns fields: it cannot raise a
            // callback after assignment. A read/ownership failure is a clean rejection.
            return false;
        }
        Applied = true;
        return true;
    }
    public void Seal()
    {
        if (Applied && !Disposed)
            Sealed = true;
    }
    public void Dispose()
    {
        if (Disposed)
            return;
        Disposed = true;
        if (!Sealed && Applied)
        {
            // Contract-compliant payment never invokes a callback between these CAS operations.
            // If another mechanism nevertheless removed/changed the sample, don't overwrite it.
            try { RollbackFailed = !_compareExchange(After, Before); }
            catch { RollbackFailed = true; }
        }
    }
}
