using Robust.Shared.Serialization;

namespace Content.Shared.Cargo.Events;

/// <summary>
/// Raised on a client request pallet sale
/// </summary>
[Serializable, NetSerializable]
public sealed class CargoPalletSellMessage : BoundUserInterfaceMessage
{
    public Guid Quote;
    public CargoPalletSellMessage(Guid quote = default) => Quote = quote;
}

[Serializable, NetSerializable]
public sealed class CargoPalletSaleQuote(Guid quote, long payment, long fullPrice, long discounted) : BoundUserInterfaceMessage
{
    public readonly Guid Quote = quote;
    public readonly long Payment = payment, FullPrice = fullPrice, Discounted = discounted;
}
