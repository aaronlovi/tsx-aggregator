using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.Configuration;
using tsx_aggregator.models;
using tsx_ops;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>tsx-ops reads the "Scoring" settings with tsx-aggregator's keys, so its snapshots score like the API.</summary>
public class TsxOpsScoringOptionsTests {
    private static ScoringOptions Read(Dictionary<string, string?> settings) {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return OpsContext.CreateForTests(configuration, new StringWriter()).GetScoringOptions();
    }

    [Fact]
    public void GetScoringOptions_WhenTheSettingsAreGiven_ReadsThem() {
        ScoringOptions scoring = Read(new() {
            ["Scoring:RoeConsistencyMinYears"] = "3",
            ["Scoring:RoeConsistencyWindowYears"] = "6",
            ["Scoring:RoeConsistencyMinUsableYears"] = "2",
            ["Scoring:MaxPriceTargetReturnPct"] = "7.5",
        });

        Assert.Equal(3, scoring.RoeConsistencyMinYears);
        Assert.Equal(6, scoring.RoeConsistencyWindowYears);
        Assert.Equal(2, scoring.RoeConsistencyMinUsableYears);
        Assert.Equal(7.5m, scoring.MaxPriceTargetReturnPct);
    }

    [Fact]
    public void GetScoringOptions_WhenNothingIsGiven_GivesTheDefaults() {
        ScoringOptions scoring = Read([]);

        Assert.Equal(ScoringOptions.DefaultRoeConsistencyMinYears, scoring.RoeConsistencyMinYears);
        Assert.Equal(ScoringOptions.DefaultRoeConsistencyWindowYears, scoring.RoeConsistencyWindowYears);
        Assert.Equal(ScoringOptions.DefaultRoeConsistencyMinUsableYears, scoring.RoeConsistencyMinUsableYears);
        Assert.Equal(ScoringOptions.DefaultMaxPriceTargetReturnPct, scoring.MaxPriceTargetReturnPct);
    }

    [Fact]
    public void GetScoringOptions_WhenTheSettingsAreInvalid_RefusesThem() =>
        Assert.Throws<UsageException>(() => Read(new() { ["Scoring:MaxPriceTargetReturnPct"] = "0" }));
}
