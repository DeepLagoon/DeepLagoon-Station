using Content.Shared._DeepLagoon.Economy;
using NUnit.Framework;

namespace Content.Tests.Shared;

[TestFixture]
public sealed class TradeCurrencyTests
{
    [TestCase("0.001", "goida", 1L)]
    [TestCase("1,234", "ideas", 1234L)]
    [TestCase("1000", "spessos", 1000L)]
    public void PricesUseExactSmallestUnits(string input, string currency, long expected)
    {
        Assert.That(TradeCurrency.TryParse(input, currency, out var value), Is.True);
        Assert.That(value, Is.EqualTo(expected));
    }

    [TestCase("0.0001", "contrib")]
    [TestCase("1.5", "spessos")]
    [TestCase("1e6", "ideas")]
    [TestCase("79228162514264337593543950335", "goida")]
    [TestCase("-1", "contrib")]
    public void InvalidPrecisionAndOverflowAreRejected(string input, string currency) =>
        Assert.That(TradeCurrency.TryParse(input, currency, out _), Is.False);
}
