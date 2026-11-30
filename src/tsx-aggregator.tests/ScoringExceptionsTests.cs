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

    [Fact]
    public void EquivalentShares_ForCymbria_CountsClassJAtItsClassAValue() {
        Assert.Equal(22_590_224L, ScoringExceptions.EquivalentShares("CYB", 21_771_611L));
    }

    [Fact]
    public void EquivalentShares_ForAnUnlistedInstrument_IsUnchanged() {
        Assert.Equal(21_771_611L, ScoringExceptions.EquivalentShares("URB.A", 21_771_611L));
    }
}
