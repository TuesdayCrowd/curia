using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Canon.Json;
using Xunit;

namespace Curia.Canon.Tests.Json;

/// <summary>
/// R6.90 (errata G166): a number is written as the shortest decimal that reads back as the same double, the nearest of those, and the even one of two equally near. The powers of two are held by
/// <c>conformance/numbers/</c>; here are the exact ties, whose expected text was checked against ECMAScript's <c>String(x)</c>, and the reading back.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement they enforce verbatim.")]
public sealed class JsonNumberTests
{
    [Theory]
    [InlineData(629266065803222.25, "629266065803222.2")]
    [InlineData(9668674093580.0625, "9668674093580.062")]
    [InlineData(9914481542787.0625, "9914481542787.062")]
    [InlineData(-9789431268902.0625, "-9789431268902.062")]
    [InlineData(-9356919416932.0625, "-9356919416932.062")]
    [InlineData(-9817943341338.0625, "-9817943341338.062")]
    [InlineData(-8975258902829.0625, "-8975258902829.062")]
    [InlineData(82109349177293.375, "82109349177293.38")]
    [InlineData(-75139545666212.375, "-75139545666212.38")]
    [InlineData(-99099120894729.375, "-99099120894729.38")]
    [InlineData(87710758523537.375, "87710758523537.38")]
    [InlineData(72490054649030.375, "72490054649030.38")]
    [InlineData(-86772742533763.375, "-86772742533763.38")]
    public void R6_90_AnExactTieTakesTheEvenLastDigit(double value, string expected) =>
        Assert.Equal(expected, JsonNumber.Serialize(value));

    [Fact]
    public void R6_90_EveryPowerOfTwoAndItsNeighboursReadBack()
    {
        var wrong = new List<string>();
        for (var e = -1074; e <= 1023; e++)
        {
            var power = Math.ScaleB(1.0, e);
            foreach (var value in new[] { Math.BitDecrement(power), power, Math.BitIncrement(power) })
            {
                var text = JsonNumber.Serialize(value);
                if (double.Parse(text, CultureInfo.InvariantCulture) != value) wrong.Add($"2^{e}: {text}");
            }
        }

        Assert.Empty(wrong);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void R6_90_ANonFiniteValueHasNoText(double value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => JsonNumber.Serialize(value));
}
