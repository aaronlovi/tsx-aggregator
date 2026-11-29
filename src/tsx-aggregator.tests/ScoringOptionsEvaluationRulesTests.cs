using InnoAndLogic.Scoring.Rules.Options;
using tsx_aggregator.models;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// tsx's "Scoring" settings as the shared core's <see cref="EvaluationRules"/> (Shared Scoring LLD 5 and 14.1, T7): the
/// settings tsx has are passed, the rest keep the core's defaults.
/// </summary>
public class ScoringOptionsEvaluationRulesTests {
    [Fact]
    public void ToEvaluationRules_WhenTheSettingsAreNotTheDefaults_PassesEachOne() {
        var scoring = new ScoringOptions {
            RoeConsistencyMinYears = 3, RoeConsistencyWindowYears = 6, RoeConsistencyMinUsableYears = 2, MaxPriceTargetReturnPct = 7.5m,
        };

        EvaluationRules rules = scoring.ToEvaluationRules();

        Assert.Equal(3, rules.RoeConsistencyMinYears);
        Assert.Equal(6, rules.RoeConsistencyWindowYears);
        Assert.Equal(2, rules.RoeConsistencyMinUsableYears);
        Assert.Equal(7.5m, rules.MaxPriceTargetReturnPct);
        Assert.Equal(ScoringOptions.StaleReportMonths, rules.StaleReportMonths);
    }

    [Fact]
    public void ToEvaluationRules_WhenGivenDefaultSettings_KeepsTheCoreDefaultsForTheRest() {
        EvaluationRules rules = new ScoringOptions().ToEvaluationRules();

        Assert.Equal(new EvaluationRules(), rules);
        Assert.True(rules.Validate().IsSuccess);
    }
}
