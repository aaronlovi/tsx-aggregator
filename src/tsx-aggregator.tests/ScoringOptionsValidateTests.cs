using tsx_aggregator.models;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// tsx-aggregator refuses to start on bad "Scoring" settings (Program), since they would change every score. Restores the
/// coverage T8a's removal of the old rule tests took with it.
/// </summary>
public class ScoringOptionsValidateTests {
    [Fact]
    public void Validate_WhenTheSettingsAreTheDefaults_IsValid() {
        var scoring = new ScoringOptions();

        Assert.Null(scoring.Validate());
        Assert.Equal(8m, scoring.MaxPriceTargetReturnPct);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(8)]
    [InlineData(100)]
    public void Validate_WhenTheMaxPriceTargetIsAboveZeroAndAtMost100_IsValid(double targetPct) =>
        Assert.Null(new ScoringOptions { MaxPriceTargetReturnPct = (decimal)targetPct }.Validate());

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(100.1)]
    public void Validate_WhenTheMaxPriceTargetIsOutOfRange_NamesIt(double targetPct) =>
        Assert.Contains("MaxPriceTargetReturnPct", new ScoringOptions { MaxPriceTargetReturnPct = (decimal)targetPct }.Validate());

    [Theory]
    [InlineData(0, 5)]
    [InlineData(6, 5)]
    [InlineData(1, 0)]
    public void Validate_WhenTheMinYearsAreNotBetween1AndTheWindow_NamesThem(int minYears, int windowYears) =>
        Assert.Contains("RoeConsistencyMinYears", new ScoringOptions { RoeConsistencyMinYears = minYears, RoeConsistencyWindowYears = windowYears }.Validate());

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Validate_WhenTheMinUsableYearsAreNotBetween1AndTheWindow_NamesThem(int minUsableYears) =>
        Assert.Contains("RoeConsistencyMinUsableYears", new ScoringOptions { RoeConsistencyMinUsableYears = minUsableYears }.Validate());
}
