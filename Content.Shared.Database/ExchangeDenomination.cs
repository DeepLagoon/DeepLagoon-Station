namespace Content.Shared.Database;

/// <summary>Stored integer units never change; the displayed denomination was split one hundred to one.</summary>
public static class ExchangeDenomination
{
    public const long LegacyUnitsPerCoin = 1000;
    public const long Scale = 100;
    public const long UnitsPerCoin = LegacyUnitsPerCoin / Scale;
    public const long PhysicalCoinUnits = LegacyUnitsPerCoin;
}
