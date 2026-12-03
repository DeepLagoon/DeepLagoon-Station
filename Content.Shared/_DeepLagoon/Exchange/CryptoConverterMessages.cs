using Robust.Shared.Serialization;

namespace Content.Shared._DeepLagoon.Exchange;

[Serializable, NetSerializable]
public enum CryptoConverterUiKey : byte { Key }

[Serializable, NetSerializable]
public sealed class CryptoConverterAction(string action) : BoundUserInterfaceMessage
{
    public readonly string Action = action;
}

[Serializable, NetSerializable]
public sealed class CryptoConverterUpdate : BoundUserInterfaceMessage
{
    public bool Bound, Powered, Busy, CanControl;
    public string Address = "", Balance = "—", Spot = "—", Average = "—", Chance = "—", Status = "";
    public int Remaining, Coins = 10, Produced;
    public string Asset = "GOI", Reward = "TK", Accent = "#87d8c0", NextThreshold = "—";
    public int HourlyRate = 100, Level, HoldRemaining;
}
