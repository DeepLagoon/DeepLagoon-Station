using System.Globalization;

namespace Content.Shared._DeepLagoon.Economy;

/// <summary>Prices are persisted and transmitted as integer smallest units, never floating point coins.</summary>
public static class TradeCurrency
{
    public const string Spessos = "spessos";
    public const long UnitsPerCoin = Content.Shared.Database.ExchangeDenomination.UnitsPerCoin;
    public static readonly string[] All = [Spessos, "contrib", "ideas", "goida"];
    public static bool Valid(string currency) => currency is Spessos or "contrib" or "ideas" or "goida";
    public static string Symbol(string currency) => currency switch { "contrib" => "CTB", "ideas" => "IDEA", "goida" => "GOI", _ => "спессо" };
    public static string Format(long units, string currency) => currency == Spessos
        ? units.ToString("N0", CultureInfo.CurrentCulture) + " " + Symbol(currency)
        : ((decimal)units / UnitsPerCoin).ToString("0.###", CultureInfo.CurrentCulture) + " " + Symbol(currency);
    public static bool TryParse(string text, string currency, out long units)
    {
        units = 0;
        if (!Valid(currency) || !decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var coins)) return false;
        if (coins > 1000000000) return false;
        var value = coins * (currency == Spessos ? 1 : UnitsPerCoin);
        if (value < 1 || value > 1000000000 || decimal.Truncate(value) != value) return false;
        units = (long)value;
        return true;
    }
}
