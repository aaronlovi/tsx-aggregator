using tsx_aggregator.models;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>The per-instrument corrections to TMX's data (Scoring Fixes Plan V17, V21).</summary>
public class ScoringExceptionsTests {
    [Theory]
    [InlineData("SFC", true)]  // its 2023 gain on buying ivari is real
    [InlineData("GWO", false)] // the guard catches data errors here
    [InlineData("IAG", false)]
    public void AreSaleGainsTrusted_ForAnInstrument_IsTrueOnlyWhenListed(string instrumentSymbol, bool expected) {
        Assert.Equal(expected, ScoringExceptions.AreSaleGainsTrusted(instrumentSymbol));
    }
}
