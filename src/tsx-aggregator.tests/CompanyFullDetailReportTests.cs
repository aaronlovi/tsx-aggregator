using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Evaluation;
using tsx_aggregator.models;
using tsx_aggregator.Services;
using Xunit;
using CheckResult = tsx_aggregator.models.CheckResult;
using CoreFinancialGroup = InnoAndLogic.Scoring.Rules.Common.FinancialGroup;

namespace tsx_aggregator.tests;

/// <summary>
/// The company page's report over the shared core's ScoreResult (Shared Scoring LLD 14.1, T8a): figures are the core's
/// display figures, checks and score its verdict, in the REST shape the app binds to. The rules themselves are the core's
/// and tested there (and by the 102 shared cases); these tests pin the mapping.
/// </summary>
public class CompanyFullDetailReportTests {
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Report_WhenScored_TakesTheFiguresFromTheCore() {
        CompanyFigures figures = ScoredReports.AllPass() with {
            CurrentDebt = 50_000_000m, TotalDebt = 150_000_000m, LatestOwnerEarnings = 120_000_000m, LatestNetCashFlow = 90_000_000m,
            LatestDividendsPaid = 20_000_000m, AverageDividends = 10_000_000m, CurrentRetainedEarningsEstimated = true,
        };

        CompanyFullDetailReport report = ScoredReports.Report(figures);

        Assert.Equal(ReportScoringState.Scored, report.ScoringState);
        Assert.Equal(1_000_000_000m, report.CurTotalShareholdersEquity);
        Assert.Equal(1_000_000_000m, report.CurBookValue);
        Assert.Equal(100_000_000m, report.CurLongTermDebt);
        Assert.Equal(50_000_000m, report.CurShortTermDebt);
        Assert.Equal(150_000_000m, report.CurTotalDebt);
        Assert.Equal(150_000_000m, report.AverageNetCashFlow);
        Assert.Equal(150_000_000m, report.AverageOwnerEarnings);
        Assert.Equal(120_000_000m, report.LatestOwnerEarnings);
        Assert.Equal(90_000_000m, report.LatestNetCashFlow);
        Assert.Equal(20_000_000m, report.CurDividendsPaid);
        Assert.Equal(10_000_000m, report.AverageDividendsPaid);
        Assert.Equal(500_000_000m, report.CurAdjustedRetainedEarnings);
        Assert.Equal(100_000_000m, report.OldestRetainedEarnings);
        Assert.True(report.CurRetainedEarningsEstimated);
        Assert.False(report.OldestRetainedEarningsEstimated);
        Assert.Equal(1_150_000_000m, report.EstimatedNextYearBookValue_FromCashFlow);
        Assert.Equal(1_150_000_000m, report.EstimatedNextYearBookValue_FromOwnerEarnings);
    }

    [Fact]
    public void Report_WhenScored_TakesTheRatiosAndPriceFromTheCore() {
        CompanyFullDetailReport report = ScoredReports.Report(ScoredReports.AllPass() with {
            RoeOwnerEarnings = ScoredReports.Roe(12m, 12m, 12m, 12m, 12m, 12m) });
        ScoreResult score = ScoredReports.Evaluate(ScoredReports.AllPass() with {
            RoeOwnerEarnings = ScoredReports.Roe(12m, 12m, 12m, 12m, 12m, 12m) });

        Assert.Equal(1_000_000_000m, report.CurMarketCap);
        Assert.Equal(score.DebtToEquity, report.DebtToEquityRatio);
        Assert.Equal(score.PriceToBook, report.CurPriceToBookRatio);
        Assert.Equal(score.DebtToBook, report.LongTermDebtToBookRatio);
        Assert.Equal(0.15m, report.ReturnOnEquity_FromCashFlow); // the core's percent as the fraction the API has served
        Assert.Equal(0.12m, report.ReturnOnEquity_FromOwnerEarnings);
        Assert.Equal(score.EstimatedReturnCashFlow, report.EstimatedNextYearTotalReturnPercentage_FromCashFlow);
        Assert.Equal(score.EstimatedReturnOwnerEarnings, report.EstimatedNextYearTotalReturnPercentage_FromOwnerEarnings);
        Assert.Equal(score.MaxPrice, report.MaxPrice);
        Assert.Equal(score.PercentageUpside, report.PercentageUpside);
    }

    [Fact]
    public void Report_WhenScoredOrdinary_MapsEachCheckInOrder() {
        // Neighbouring checks differ: 1 fails (equity), 2 passes (book 200M over the 187.5M floor), 3 fails (P/B 5)
        CompanyFigures figures = ScoredReports.AllPass() with { Equity = -1m, BookValue = 200_000_000m, AdjustedRetainedEarnings = null };

        CompanyFullDetailReport report = ScoredReports.Report(figures);
        ScoreResult score = ScoredReports.Evaluate(figures);

        CheckResult[] shown = [
            report.DoesPassCheck_DebtToEquitySmallEnough, report.DoesPassCheck_BookValueBigEnough, report.DoesPassCheck_PriceToBookSmallEnough,
            report.DoesPassCheck_AvgCashFlow_Positive, report.DoesPassCheck_AvgOwnerEarningsPositive,
            report.DoesPassCheck_EstNextYearTotalReturn_CashFlow_BigEnough, report.DoesPassCheck_EstNextYeartotalReturn_OwnerEarnings_BigEnough,
            report.DoesPassCheck_EstNextYearTotalReturn_CashFlow_NotTooBig, report.DoesPassCheck_EstNextYeartotalReturn_OwnerEarnings_NotTooBig,
            report.DoesPassCheck_DebtToBookRatioSmallEnough, report.DoesPassCheck_RetainedEarningsPositive, report.DoesPassCheck_IsHistoryLongEnough,
            report.DidAdjustedRetainedEarningsIncrease, report.DoesPassCheck_ROE_FromCashFlow_BigEnough, report.DoesPassCheck_ROE_FromOwnerEarnings_BigEnough,
            report.DoesPassCheck_ROE_FromOwnerEarnings_Consistent,
        ];
        for (int i = 0; i < 16; i++)
            Assert.Equal(score.Checks[i].Outcome.ToString(), shown[i].ToString());
        Assert.Equal(CheckResult.Fail, report.DoesPassCheck_DebtToEquitySmallEnough);
        Assert.Equal(CheckResult.Pass, report.DoesPassCheck_BookValueBigEnough);
        Assert.Equal(CheckResult.Fail, report.DoesPassCheck_PriceToBookSmallEnough);
        Assert.Equal(CheckResult.NotAvailable, report.DoesPassCheck_RetainedEarningsPositive);
        Assert.Equal(score.Score, report.OverallScore);
        Assert.Equal(score.NotAvailableChecks, report.NotAvailableCount);
        Assert.Equal(shown, report.AllChecks);
        Assert.False(report.DoesPassCheck_Overall);
    }

    [Fact]
    public void Report_WhenAllPass_IsOverallAndTopScore() {
        CompanyFullDetailReport report = ScoredReports.Report(ScoredReports.AllPass());

        Assert.Equal(16, report.OverallScore);
        Assert.True(report.DoesPassCheck_Overall);
        Assert.True(report.IsTopScore);
    }

    [Fact]
    public void Report_WhenTheNewestReportIsStale_IsNotATopScore() {
        CompanyFullDetailReport report = ScoredReports.Report(ScoredReports.AllPass() with { NewestReportDate = new DateOnly(2025, 1, 31) });

        Assert.True(report.IsStale);
        Assert.Equal(16, report.OverallScore);
        Assert.False(report.IsTopScore);
    }

    [Theory]
    [InlineData(new double[] { 12, 11, 9, 13, 10.5 }, 5, 4, 4)]  // 4 of 5 years at 10% or more
    [InlineData(new double[] { 12, 9, 13 }, 3, 2, 2)]             // fewer usable years: the same one miss allowed
    [InlineData(new double[] { 12, 10 }, null, null, null)]      // under the usable minimum: n/a
    public void Report_WhenScoredOrdinary_ExplainsCheck16(double[] yearPcts, int? considered, int? above, int? required) {
        decimal[] pcts = Array.ConvertAll(yearPcts, p => (decimal)p);
        CompanyFullDetailReport report = ScoredReports.Report(ScoredReports.AllPass() with { RoeOwnerEarnings = ScoredReports.Roe(11m, pcts) });

        Assert.Equal(considered, report.RoeOwnerEarningsYearsConsidered);
        Assert.Equal(above, report.RoeOwnerEarningsYearsAbove10);
        Assert.Equal(required, report.RoeOwnerEarningsYearsRequired);
    }

    [Fact]
    public void Report_WhenAUsdReporterTradesInCad_ShowsTheConvertedFiguresAndTheRate() {
        CompanyFullDetailReport report = ScoredReports.Report(ScoredReports.AllPass() with { ReportingCurrency = "USD" });

        Assert.Equal(1_250_000_000m, report.CurBookValue);
        Assert.Equal("USD", report.ReportingCurrency);
        Assert.Equal(1.25m, report.CurrencyRate);
        Assert.Equal("2026-10-30", report.CurrencyRateDate);
        Assert.Equal("boc", report.CurrencyRateSource);
        Assert.Equal("CAD", report.DisplayCurrency);
        Assert.False(report.FxMissing);
    }

    [Fact]
    public void Report_WhenTheRateIsMissing_ShowsUnconvertedFiguresInTheirCurrency() {
        CompanyFullDetailReport report = ScoredReports.Report(ScoredReports.AllPass() with { ReportingCurrency = "AUD" });

        Assert.True(report.FxMissing);
        Assert.Equal(1_000_000_000m, report.CurBookValue);
        Assert.Equal("AUD", report.DisplayCurrency);
        Assert.Equal(1m, report.CurrencyRate);
        Assert.Null(report.CurrencyRateDate);
        Assert.Null(report.MaxPrice);
    }

    [Theory]
    [InlineData(ReportScoringState.Rebuilding)]
    [InlineData(ReportScoringState.Failed)]
    public void Report_WhenNotScored_HasNoFiguresAndEveryCheckNotAvailable(ReportScoringState state) {
        var report = new CompanyFullDetailReport(ScoredReports.Listing(), state, score: null, new ScoringOptions());

        Assert.Equal(state, report.ScoringState);
        Assert.Null(report.CurBookValue);
        Assert.Null(report.MaxPrice);
        Assert.Equal(0m, report.CurLongTermDebt);
        Assert.Equal(0, report.OverallScore);
        Assert.Equal(16, report.NotAvailableCount);
        Assert.All(report.AllChecks, check => Assert.Equal(CheckResult.NotAvailable, check));
        Assert.False(report.IsTopScore);
        Assert.Null(report.FinancialScorecard);
        Assert.Equal(10m, report.PricePerShare);
    }

    [Fact]
    public void Report_WhenTheStateAndScoreDisagree_Throws() {
        ScoreResult score = ScoredReports.Evaluate(ScoredReports.AllPass());

        _ = Assert.Throws<ArgumentException>(() => new CompanyFullDetailReport(ScoredReports.Listing(), ReportScoringState.Rebuilding, score, new ScoringOptions()));
        _ = Assert.Throws<ArgumentException>(() => new CompanyFullDetailReport(ScoredReports.Listing(), ReportScoringState.Scored, null, new ScoringOptions()));
    }

    [Fact]
    public void Report_WhenTheScoreHasNot16Checks_Throws() {
        ScoreResult score = ScoredReports.Evaluate(ScoredReports.AllPass());
        ScoreResult short15 = score with { Checks = [.. System.Linq.Enumerable.Take(score.Checks, 15)] };

        _ = Assert.Throws<ArgumentException>(() => new CompanyFullDetailReport(ScoredReports.Listing(), ReportScoringState.Scored, short15, new ScoringOptions()));
    }

    // ---- The financial scorecard ----

    private static CompanyFigures Bank() => ScoredReports.AllPass() with {
        Group = CoreFinancialGroup.Bank,
        Financial = new FinancialFigures {
            AverageNetIncome = 150_000_000m, AverageEconomicEarnings = 140_000_000m, AverageCommonDividends = 40_000_000m,
            LowerEarnings = 140_000_000m, RoeNetIncome = ScoredReports.Roe(15m, 15m, 15m, 15m), RoeEconomic = ScoredReports.Roe(14m, 14m, 14m, 14m),
            BookMultiple = 1.5m, Payout = 0.2857m, Quality = 0.93m, QualityYears = 5, Growth = 0.08m, GrowthYears = 5, ConsistencyYears = 5,
            ConsistencyPassingYears = 4, EquityToAssetsPct = 6m, TangibleCommonEquity = 900_000_000m,
        },
    };

    [Fact]
    public void Report_WhenFinancial_ScoresOnTheFinancialScorecardAndTheOrdinaryChecksAreNotAvailable() {
        CompanyFullDetailReport report = ScoredReports.Report(Bank());
        ScoreResult score = ScoredReports.Evaluate(Bank());

        Assert.NotNull(report.FinancialScorecard);
        Assert.Equal(FinancialGroup.Bank, report.FinancialScorecard.Group);
        Assert.Equal(score.Score, report.OverallScore);
        Assert.Equal(CheckResult.NotAvailable, report.DoesPassCheck_DebtToEquitySmallEnough);
        Assert.Equal(CheckResult.NotAvailable, report.DoesPassCheck_ROE_FromOwnerEarnings_Consistent);
        Assert.Null(report.RoeOwnerEarningsYearsConsidered);
        for (int i = 0; i < 16; i++)
            Assert.Equal(score.Checks[i].Outcome.ToString(), report.AllChecks[i].ToString());
    }

    [Fact]
    public void Report_WhenFinancial_ShowsEachCheckWithTheCoreNameThresholdAndUnit() {
        FinancialScorecard scorecard = ScoredReports.Report(Bank()).FinancialScorecard!;
        ScoreResult score = ScoredReports.Evaluate(Bank());

        Assert.Equal(16, scorecard.Checks.Count);
        for (int i = 0; i < 16; i++) {
            Assert.Equal(i + 1, scorecard.Checks[i].Number);
            Assert.Equal(score.Checks[i].Name, scorecard.Checks[i].Name);
            Assert.Equal(score.Checks[i].Threshold, scorecard.Checks[i].Threshold);
            Assert.Equal(score.Checks[i].Figure, scorecard.Checks[i].Value);
        }
        string[] units = ["percent", "money", "times", "money", "money", "percent", "percent", "percent", "ratio", "ratio", "money", "years",
            "ratio", "percent", "percent", "years"];
        for (int i = 0; i < 16; i++)
            Assert.Equal(units[i], scorecard.Checks[i].Unit);
        Assert.Equal(5, scorecard.Checks[15].OutOf);
        Assert.Null(scorecard.Checks[0].OutOf);
    }

    [Fact]
    public void Report_WhenFinancial_ShowsTheScorecardFigures() {
        FinancialScorecard scorecard = ScoredReports.Report(Bank()).FinancialScorecard!;
        ScoreResult score = ScoredReports.Evaluate(Bank());

        Assert.Equal(6m, scorecard.EquityToAssetsPct);
        Assert.Equal(900_000_000m, scorecard.TangibleCommonEquity);
        Assert.Equal(150_000_000m, scorecard.NetIncome);
        Assert.Equal(140_000_000m, scorecard.EconomicEarnings);
        Assert.Equal(1_000m, scorecard.AverageEquity); // ScoredReports.Roe: 1,000 of average equity a year
        Assert.Equal(140_000_000m, scorecard.LowerEarnings);
        Assert.Equal(0.15m, scorecard.RoeNetIncome);
        Assert.Equal(0.14m, scorecard.RoeEconomic);
        Assert.Equal(1.5m, scorecard.BookMultiple);
        Assert.Equal(score.Checks[2].Figure / 1.5m, scorecard.PriceToFairBook); // market cap ÷ (multiple × tangible book)
        Assert.Equal(0.2857m, scorecard.Payout);
        Assert.Equal(0.93m, scorecard.Quality);
        Assert.Equal(0.08m, scorecard.BookPlusDividendsGrowth);
        Assert.Equal(5, scorecard.RoeYearsConsidered);
        Assert.Equal(4, scorecard.RoeYearsAbove);
        Assert.Equal(score.MaxPrice, scorecard.MaxPrice);
    }

    // ---- From the gRPC reply ----

    [Fact]
    public void FromReplyItem_WhenScored_GivesTheSameReportAsTheScore() {
        GetStocksDataReplyItem item = ScoredReports.Item(ScoredReports.AllPass(), "ABC", "Abc Corp");
        item.MostRecentAnnualReportDate = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero));

        CompanyFullDetailReport fromItem = CompanyFullDetailReport.FromReplyItem(item);
        CompanyFullDetailReport direct = ScoredReports.Report(ScoredReports.AllPass(),
            ScoredReports.Listing() with { MostRecentQuarterlyReportDate = null, CompanyName = "Abc Corp" });

        AssertSameJson(JsonSerializer.SerializeToNode(direct, WebJsonOptions), JsonSerializer.SerializeToNode(fromItem, WebJsonOptions), "$");
    }

    /// <summary>Equal JSON, numbers compared by value: the gRPC decimal keeps 9 places, so 87.5 may come back as 87.500.</summary>
    private static void AssertSameJson(JsonNode? expected, JsonNode? actual, string path) {
        switch (expected) {
            case JsonObject expectedObject: {
                JsonObject actualObject = Assert.IsType<JsonObject>(actual);
                Assert.Equal(expectedObject.Count, actualObject.Count);
                foreach ((string name, JsonNode? value) in expectedObject)
                    AssertSameJson(value, actualObject[name], path + "." + name);
                break;
            }
            case JsonArray expectedArray: {
                JsonArray actualArray = Assert.IsType<JsonArray>(actual);
                Assert.Equal(expectedArray.Count, actualArray.Count);
                for (int i = 0; i < expectedArray.Count; i++)
                    AssertSameJson(expectedArray[i], actualArray[i], path + "[" + i + "]");
                break;
            }
            case JsonValue expectedValue when expectedValue.GetValueKind() == JsonValueKind.Number:
                Assert.True(expectedValue.GetValue<decimal>() == actual!.GetValue<decimal>(), path);
                break;
            default:
                Assert.True(JsonNode.DeepEquals(expected, actual), path);
                break;
        }
    }

    [Theory]
    [InlineData(ScoringState.Rebuilding, ReportScoringState.Rebuilding)]
    [InlineData(ScoringState.Failed, ReportScoringState.Failed)]
    [InlineData(ScoringState.Unspecified, ReportScoringState.Rebuilding)] // an older server: not scored by the core
    public void FromReplyItem_WhenNotScored_KeepsTheStateWithoutAScore(ScoringState sent, ReportScoringState shown) {
        GetStocksDataReplyItem item = ScoredReports.Item(ScoredReports.AllPass(), "ABC", "Abc Corp");
        item.ScoringState = sent;
        item.Score = null;

        CompanyFullDetailReport report = CompanyFullDetailReport.FromReplyItem(item);

        Assert.Equal(shown, report.ScoringState);
        Assert.Equal(0, report.OverallScore);
    }

    [Fact]
    public void Json_WhenSerialized_HasTheScoringStateAsAString() {
        JsonObject json = JsonNode.Parse(JsonSerializer.Serialize(ScoredReports.Report(ScoredReports.AllPass()), WebJsonOptions))!.AsObject();

        Assert.Equal("Scored", json["scoringState"]!.GetValue<string>());
        Assert.Equal("Pass", json["doesPassCheck_DebtToEquitySmallEnough"]!.GetValue<string>());
        Assert.False(json.ContainsKey("allChecks"));
        Assert.False(json.ContainsKey("isTopScore"));
    }

    [Theory]
    [InlineData(ReportScoringState.Rebuilding)]
    [InlineData(ReportScoringState.Failed)]
    public void CurMarketCap_WhenNotScored_IsThePriceTimesTheShareCount(ReportScoringState state) {
        var report = new CompanyFullDetailReport(ScoredReports.Listing(price: 12.5m, shares: 4_000_000), state, score: null, new ScoringOptions());

        Assert.Equal(50_000_000m, report.CurMarketCap);
    }

    [Theory]
    [InlineData(0, 4_000_000)]
    [InlineData(12.5, 0)]
    public void CurMarketCap_WhenNotScoredWithoutAQuoteOrShares_IsNull(double price, long shares) {
        var report = new CompanyFullDetailReport(ScoredReports.Listing(price: (decimal)price, shares: shares), ReportScoringState.Rebuilding,
            score: null, new ScoringOptions());

        Assert.Null(report.CurMarketCap);
    }

    // FromReplyItem's defaults for an item without a price or from an older server (restored: T8a's rule-test removal took them)

    [Fact]
    public void FromReplyItem_WhenThePriceIsUnset_IsZeroWithoutAMarketCap() {
        // Threw a NullReferenceException in the DecimalValue conversion (code review, step 6)
        var item = new GetStocksDataReplyItem {
            Exchange = "TSX", CompanySymbol = "TST", InstrumentSymbol = "TST", CompanyName = "Test Co", InstrumentName = "Test Co Common",
            CurrentNumShares = 100, NumAnnualProcessedCashFlowReports = 5,
        };

        CompanyFullDetailReport report = CompanyFullDetailReport.FromReplyItem(item);

        Assert.Equal(0m, report.PricePerShare);
        Assert.Null(report.CurMarketCap);
    }

    [Fact]
    public void FromReplyItem_WhenTheSettingsAreSent_ReadsThem() {
        var item = new GetStocksDataReplyItem {
            Exchange = "TSX", PerSharePrice = 10m, RoeConsistencyMinYears = 3, RoeConsistencyWindowYears = 6, RoeConsistencyMinUsableYears = 2,
            MaxPriceTargetReturnPct = 7.5m,
        };

        CompanyFullDetailReport report = CompanyFullDetailReport.FromReplyItem(item);

        Assert.Equal(3, report.RoeConsistencyMinYears);
        Assert.Equal(6, report.RoeConsistencyWindowYears);
        Assert.Equal(2, report.RoeConsistencyMinUsableYears);
        Assert.Equal(7.5m, report.MaxPriceTargetReturnPct);
    }

    [Fact]
    public void FromReplyItem_WhenTheSettingsAreZeroOrUnset_UsesTheDefaults() {
        // An older server sends none of them; a target of 0 is no target
        var olderServer = new GetStocksDataReplyItem { Exchange = "TSX", PerSharePrice = 10m };
        var zeroTarget = new GetStocksDataReplyItem { Exchange = "TSX", PerSharePrice = 10m, MaxPriceTargetReturnPct = 0m };

        CompanyFullDetailReport report = CompanyFullDetailReport.FromReplyItem(olderServer);

        Assert.Equal(ScoringOptions.DefaultRoeConsistencyMinYears, report.RoeConsistencyMinYears);
        Assert.Equal(ScoringOptions.DefaultRoeConsistencyWindowYears, report.RoeConsistencyWindowYears);
        Assert.Equal(ScoringOptions.DefaultRoeConsistencyMinUsableYears, report.RoeConsistencyMinUsableYears);
        Assert.Equal(ScoringOptions.DefaultMaxPriceTargetReturnPct, report.MaxPriceTargetReturnPct);
        Assert.Equal(ScoringOptions.DefaultMaxPriceTargetReturnPct, CompanyFullDetailReport.FromReplyItem(zeroTarget).MaxPriceTargetReturnPct);
    }

    // T8c: the ordinary checks' pass conditions from the core, for the page's tooltips (check 2's floor is in the price currency)

    [Fact]
    public void OrdinaryCheckThresholds_WhenScoredOrdinary_AreTheCoresInCheckOrder() {
        CompanyFullDetailReport report = ScoredReports.Report(ScoredReports.AllPass());
        ScoreResult score = ScoredReports.Evaluate(ScoredReports.AllPass());

        Assert.NotNull(report.OrdinaryCheckThresholds);
        Assert.Equal(score.Checks.Select(c => c.Threshold), report.OrdinaryCheckThresholds);
        Assert.Equal("> 187500000 CAD", report.OrdinaryCheckThresholds[1]); // 150M USD at the test rate of 1.25
    }

    [Fact]
    public void OrdinaryCheckThresholds_WhenFinancial_IsNull() =>
        Assert.Null(ScoredReports.Report(Bank()).OrdinaryCheckThresholds);

    [Theory]
    [InlineData(ReportScoringState.Rebuilding)]
    [InlineData(ReportScoringState.Failed)]
    public void OrdinaryCheckThresholds_WhenNotScored_IsNull(ReportScoringState state) =>
        Assert.Null(new CompanyFullDetailReport(ScoredReports.Listing(), state, score: null, new ScoringOptions()).OrdinaryCheckThresholds);
}
