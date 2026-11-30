using Microsoft.Extensions.Logging.Abstractions;
using tsx_aggregator.models;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>The share count the report builder starts from (Scoring Fixes Plan V17).</summary>
public class CompanyReportBuilderTests {
    [Fact]
    public void Build_ForAnInstrumentWithAShareCountFactor_UsesTheListedClassEquivalents() {
        CompanyReport report = new CompanyReportBuilder("CYB", "Cymbria Corporation", "TSX", 21_771_611L, NullLogger.Instance).Build();

        Assert.Equal(22_590_224L, report.CurNumShares);
    }

    [Fact]
    public void Build_ForAnyOtherInstrument_UsesTheGivenShareCount() {
        CompanyReport report = new CompanyReportBuilder("TST", "Test Co", "TSX", 1_000L, NullLogger.Instance).Build();

        Assert.Equal(1_000L, report.CurNumShares);
    }
}
