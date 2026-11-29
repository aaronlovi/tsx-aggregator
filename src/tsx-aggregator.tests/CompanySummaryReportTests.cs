using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Evaluation;
using tsx_aggregator.models;
using Xunit;
using CoreFinancialGroup = InnoAndLogic.Scoring.Rules.Common.FinancialGroup;

namespace tsx_aggregator.tests;

/// <summary>
/// A company list row (TSX Next Steps 3.7): its scorecard, and for a financial company the figures its own scorecard
/// judges (ROE on net income and on economic earnings, F-14 and F-15; the earnings yields of F-6 and F-7), which the
/// lists show in place of the ordinary scorecard's ROE and est. returns.
/// </summary>
public class CompanySummaryReportTests {
    private static CompanyFigures Investment() => ScoredReports.AllPass() with {
        Group = CoreFinancialGroup.Investment,
        Financial = new FinancialFigures {
            AverageNetIncome = 150_000_000m, AverageEconomicEarnings = 140_000_000m, AverageCommonDividends = 40_000_000m,
            LowerEarnings = 140_000_000m, RoeNetIncome = ScoredReports.Roe(17m, 17m, 17m, 17m), RoeEconomic = ScoredReports.Roe(16m, 16m, 16m, 16m),
            BookMultiple = 1.5m, Payout = 0.2857m, Quality = 0.93m, QualityYears = 5, Growth = 0.08m, GrowthYears = 5, ConsistencyYears = 5,
            ConsistencyPassingYears = 4, EquityToAssetsPct = 80m, TangibleCommonEquity = 900_000_000m,
        },
    };

    [Fact]
    public void FromDetailedReport_WhenFinancial_CarriesItsScorecardAndItsOwnRoeAndYields() {
        CompanyFullDetailReport detail = ScoredReports.Report(Investment());
        ScoreResult score = ScoredReports.Evaluate(Investment());

        CompanySummaryReport row = CompanySummaryReport.FromDetailedReport(detail);

        Assert.Equal("Investment", row.Scorecard);
        Assert.Equal(0.17m, row.FinancialRoeNetIncome);
        Assert.Equal(0.16m, row.FinancialRoeEconomic);
        Assert.NotNull(score.Checks[5].Figure);
        Assert.Equal(score.Checks[5].Figure, row.FinancialEarningsYieldPct);
        Assert.Equal(score.Checks[6].Figure, row.FinancialLowerEarningsYieldPct);
    }

    [Fact]
    public void FromDetailedReport_WhenOrdinary_HasNoFinancialFigures() {
        CompanySummaryReport row = CompanySummaryReport.FromDetailedReport(ScoredReports.Report(ScoredReports.AllPass()));

        Assert.Equal("Ordinary", row.Scorecard);
        Assert.NotNull(row.ReturnOnEquity_FromOwnerEarnings);
        Assert.Null(row.FinancialRoeNetIncome);
        Assert.Null(row.FinancialRoeEconomic);
        Assert.Null(row.FinancialEarningsYieldPct);
        Assert.Null(row.FinancialLowerEarningsYieldPct);
    }

    [Fact]
    public void FromDetailedReport_WhenNotScored_HasNoScorecard() {
        var detail = new CompanyFullDetailReport(ScoredReports.Listing(), ReportScoringState.Rebuilding, score: null, new ScoringOptions());

        CompanySummaryReport row = CompanySummaryReport.FromDetailedReport(detail);

        Assert.Null(row.Scorecard);
        Assert.Null(row.FinancialRoeNetIncome);
        Assert.Null(row.FinancialEarningsYieldPct);
    }
}
