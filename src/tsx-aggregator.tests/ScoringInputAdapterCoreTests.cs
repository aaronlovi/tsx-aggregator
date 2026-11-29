using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Input;
using InnoAndLogic.Scoring.Rules.Options;
using tsx_aggregator.models;
using Xunit;
using static tsx_aggregator.tests.TestDataFactory;
using CoreAggregator = InnoAndLogic.Scoring.Rules.Aggregation.Aggregator;
using CoreFinancialGroup = InnoAndLogic.Scoring.Rules.Common.FinancialGroup;

namespace tsx_aggregator.tests;

/// <summary>
/// tsx's year-selection tests (V12, V12b, IMG's add-backs) ported onto the shared core (Shared Scoring LLD 14.1, T4d):
/// each builds a CompanyReport, passes it through <see cref="ScoringInputAdapter.Build"/> and the core's own
/// Aggregate, and expects the figures tsx's own tests expect (CompanyReportTests), now from the core.
/// </summary>
public class ScoringInputAdapterCoreTests {
    private static readonly DateOnly Fy2020 = new(2020, 12, 31);
    private static readonly DateOnly Fy2021 = new(2021, 12, 31);
    private static readonly DateOnly Fy2022 = new(2022, 12, 31);

    private static CompanyReport NewReport() => new("TST", "Test Co", "TSX", 1000);

    private static CompanyFigures Aggregate(CompanyReport report, string listingCurrency = "CAD") {
        report.ProcessReports(new List<string>());
        CompanyInput input = ScoringInputAdapter.Build(report, listingCurrency, group: null, new AggregationRules());
        Result<CompanyFigures> figures = CoreAggregator.Aggregate(input, new AggregationRules());
        Assert.True(figures.IsSuccess, figures.ErrorMessage);
        return figures.Value!;
    }

    private static RawReportDataMap YearWithOwnerEarnings(decimal ownerEarnings) =>
        CreateRawReport(("OperatingCashFlow", ownerEarnings + 10m), ("NetPPEPurchaseAndSale", -10m));

    /// <summary>A complete annual report set: cash flow with these owner earnings, balance sheet, income statement.</summary>
    private static void AddAnnualSet(CompanyReport report, DateOnly date, decimal ownerEarnings, decimal? retainedEarnings, decimal equity = 1000m) {
        report.AddAnnualCashFlowStatement(date, YearWithOwnerEarnings(ownerEarnings));
        report.AddAnnualBalanceSheet(date, retainedEarnings is decimal re
            ? CreateRawReport(("StockholdersEquity", equity), ("RetainedEarnings", re))
            : CreateRawReport(("StockholdersEquity", equity)));
        report.AddAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", 1m)));
    }

    [Theory]
    [InlineData(330, true)]
    [InlineData(329, false)]
    [InlineData(31, false)]
    public void Aggregate_WhenASecondStatementIsLessThan330DaysLater_CountsOnlyAFullYear(int daysAfterTheYearBefore, bool counts) {
        // V12: the same report under two dates (DOO, DTOL), interim reports (CPKR, PCA), another company's (IMG).
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("OperatingCashFlow", 100m), ("NetPPEPurchaseAndSale", -10m), ("ChangesInCash", 50m), ("CashDividendsPaid", 8m)));
        report.AddAnnualCashFlowStatement(Fy2021.AddDays(daysAfterTheYearBefore), CreateRawReport(
            ("OperatingCashFlow", 50m), ("NetPPEPurchaseAndSale", -10m), ("ChangesInCash", 20m), ("CashDividendsPaid", 2m)));

        CompanyFigures figures = Aggregate(report);

        Assert.Equal(counts ? 65m : 90m, figures.AverageOwnerEarnings);
        Assert.Equal(counts ? 35m : 50m, figures.AverageNetCashFlow);
        Assert.Equal(counts ? 5m : 8m, figures.AverageDividends);
        Assert.Equal(counts ? 2m : 8m, figures.LatestDividendsPaid);
        Assert.Equal(counts ? 40m : 90m, figures.LatestOwnerEarnings);
        Assert.Equal(counts ? 20m : 50m, figures.LatestNetCashFlow);
        Assert.Equal(counts ? 2 : 1, figures.HistoryYears);
    }

    [Fact]
    public void Aggregate_WhenAStatementWasDropped_MeasuresTheNextFromTheLastThatCounted() {
        // IMG: its own statements at year end, another company's on 2025-04-30, 2026-01-31 and 2026-04-30.
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(new(2024, 12, 31), YearWithOwnerEarnings(10m));
        report.AddAnnualCashFlowStatement(new(2025, 4, 30), YearWithOwnerEarnings(1000m));
        report.AddAnnualCashFlowStatement(new(2025, 12, 31), YearWithOwnerEarnings(30m)); // 245 days after the dropped one
        report.AddAnnualCashFlowStatement(new(2026, 1, 31), YearWithOwnerEarnings(1000m));
        report.AddAnnualCashFlowStatement(new(2026, 4, 30), YearWithOwnerEarnings(1000m));

        CompanyFigures figures = Aggregate(report);

        Assert.Equal(20m, figures.AverageOwnerEarnings);
        Assert.Equal(30m, figures.LatestOwnerEarnings);
    }

    [Fact]
    public void Aggregate_WhenAStatementIsNotAFullYear_ItsSalesAreNotInTheMedian() {
        // V7 / W-4: the median over the years that count is 0, not 100.
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m)));
        report.AddAnnualCashFlowStatement(Fy2020.AddDays(31), CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m), ("SaleOfPPE", 100m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m)));
        report.AddAnnualCashFlowStatement(Fy2022, CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m), ("SaleOfPPE", 100m)));

        Assert.Equal(100m, Aggregate(report).AverageOwnerEarnings);
    }

    [Fact]
    public void Aggregate_WhenTheNewestReportIsOver460DaysAfterTheLatestYear_HasNoLatestYear() {
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, YearWithOwnerEarnings(90m));
        report.AddAnnualCashFlowStatement(Fy2021.AddDays(90), YearWithOwnerEarnings(40m));
        report.AddNonAnnualBalanceSheet(Fy2021.AddDays(461), CreateRawReport(("Revenue", 1m)));

        Assert.Null(Aggregate(report).LatestOwnerEarnings);
    }

    [Theory]
    [InlineData(90, true)]
    [InlineData(329, true)]
    [InlineData(330, false)]
    public void Aggregate_WhenAnOddMonthSetIsReplacedByTheUsualYearEndSoonAfter_LeavesItOut(int daysBeforeTheUsualYearEnd, bool leftOut) {
        // V12b: CF (March year end), another company's 2022-12-31 set 90 days before its fiscal 2023.
        var fy2023 = new DateOnly(2023, 3, 31);
        CompanyReport report = NewReport();
        AddAnnualSet(report, fy2023.AddDays(-daysBeforeTheUsualYearEnd), ownerEarnings: 1000m, retainedEarnings: -500m);
        AddAnnualSet(report, fy2023, ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, fy2023.AddYears(1), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, fy2023.AddYears(2), ownerEarnings: 30m, retainedEarnings: 100m);

        CompanyFigures figures = Aggregate(report);

        Assert.Equal(leftOut ? 20m : 265m, figures.AverageOwnerEarnings);
        Assert.Equal(leftOut ? 100m : -500m, figures.OldestRetainedEarnings);
    }

    [Fact]
    public void Aggregate_WhenALeftOutSetHasTheOnlyRetainedEarnings_HasNone() {
        // CF: its own annual sheets have no retained earnings; the other company's 2022-12-31 sheet has. Not an anchor.
        CompanyReport report = NewReport();
        AddAnnualSet(report, new(2022, 12, 31), ownerEarnings: 1000m, retainedEarnings: -500m);
        AddAnnualSet(report, new(2023, 3, 31), ownerEarnings: 10m, retainedEarnings: null);
        AddAnnualSet(report, new(2024, 3, 31), ownerEarnings: 20m, retainedEarnings: null);
        AddAnnualSet(report, new(2025, 3, 31), ownerEarnings: 30m, retainedEarnings: null);

        CompanyFigures figures = Aggregate(report);

        Assert.Null(figures.AdjustedRetainedEarnings);
        Assert.Null(figures.OldestRetainedEarnings);
    }

    [Fact]
    public void Aggregate_WhenAnOddMonthSetFollowsTheUsualYearEnd_LeavesItToV12() {
        // CPKR, PCA: an interim report filed as the latest annual. V12 drops its cash flow; its balance sheet stays current.
        CompanyReport report = NewReport();
        AddAnnualSet(report, new(2023, 12, 31), ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2024, 12, 31), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2025, 9, 30), ownerEarnings: 1000m, retainedEarnings: 100m, equity: 777m);

        CompanyFigures figures = Aggregate(report);

        Assert.Equal(15m, figures.AverageOwnerEarnings);
        Assert.Equal(777m, figures.Equity);
    }

    [Fact]
    public void Aggregate_WhenAnOddMonthIsUsedTwice_TreatsItAsAnOldYearEnd() {
        // EQB: December until 2022, October since 2023 (304 days later). V12 keeps 2022, drops the 10-month 2023.
        CompanyReport report = NewReport();
        AddAnnualSet(report, new(2021, 12, 31), ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2022, 12, 31), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2023, 10, 31), ownerEarnings: 1000m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2024, 10, 31), ownerEarnings: 30m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2025, 10, 31), ownerEarnings: 40m, retainedEarnings: 100m);

        Assert.Equal(25m, Aggregate(report).AverageOwnerEarnings);
    }

    [Fact]
    public void Aggregate_WhenTheYearEndChangedWithOneOldYearStored_DropsTheOldYear() {
        // V12b's known limit: by dates alone this looks like CF; the December year is left out. None on the 2026-11-28 data.
        CompanyReport report = NewReport();
        AddAnnualSet(report, new(2020, 12, 31), ownerEarnings: 100m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2021, 6, 30), ownerEarnings: 40m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2022, 6, 30), ownerEarnings: 80m, retainedEarnings: 100m);

        Assert.Equal(60m, Aggregate(report).AverageOwnerEarnings);
    }

    [Fact]
    public void Aggregate_WhenTwoMonthsAreUsedEquallyOften_LeavesTheYearsToV12() {
        // CHLT, IFA: both Decembers are under 330 days after a March.
        CompanyReport report = NewReport();
        AddAnnualSet(report, new(2022, 3, 31), ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2022, 12, 31), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2023, 3, 31), ownerEarnings: 1000m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2023, 12, 31), ownerEarnings: 30m, retainedEarnings: 100m);

        Assert.Equal(505m, Aggregate(report).AverageOwnerEarnings);
    }

    [Fact]
    public void Aggregate_WhenThereIsNoUsualMonth_AMonthUsedOnceIsLeftToV12() {
        // March and September twice each: 2021-08-31 counts (335 days after 2020-09-30), V12 drops 2022-03-31.
        CompanyReport report = NewReport();
        AddAnnualSet(report, new(2018, 3, 31), ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2019, 9, 30), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2020, 9, 30), ownerEarnings: 30m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2021, 8, 31), ownerEarnings: 40m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2022, 3, 31), ownerEarnings: 1000m, retainedEarnings: 100m);

        Assert.Equal(25m, Aggregate(report).AverageOwnerEarnings);
    }

    [Fact]
    public void Aggregate_WhenAnotherCompanysStatementSitsBetweenTwoYears_DoesNotAddItBack() {
        // IMG: another company's dividends and buybacks; V12 leaves them out of the averages and the add-backs.
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("NetIncomeFromContinuingOperations", 50m), ("CashDividendsPaid", 0m)));
        report.AddAnnualIncomeStatement(Fy2021, CreateRawReport(("NetIncomeContinuousOperations", 50m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("StockholdersEquity", 900m), ("RetainedEarnings", 100m)));
        report.AddAnnualCashFlowStatement(Fy2021.AddDays(120), CreateRawReport(
            ("NetIncomeFromContinuingOperations", 900m), ("CashDividendsPaid", 500m),
            ("NetCommonStockIssuance", -900m), ("NetPreferredStockIssuance", 30m)));
        report.AddAnnualCashFlowStatement(Fy2022, CreateRawReport(("NetIncomeFromContinuingOperations", 50m), ("CashDividendsPaid", 10m),
            ("NetCommonStockIssuance", -20m), ("NetPreferredStockIssuance", 5m)));
        report.AddAnnualIncomeStatement(Fy2022, CreateRawReport(("NetIncomeContinuousOperations", 50m)));
        report.AddAnnualBalanceSheet(Fy2022, CreateRawReport(("StockholdersEquity", 900m), ("RetainedEarnings", 140m)));

        // 140 + 10 + 20 - 5 (FY2022 only); counting the other statement too gave 1535.
        Assert.Equal(165m, Aggregate(report).AdjustedRetainedEarnings);
    }

    [Fact]
    public void Build_WhenTheNewestSetHasACurrency_PassesIt() {
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2022, YearWithOwnerEarnings(10m));
        report.AddAnnualIncomeStatement(Fy2022, CreateRawReport(("NetIncomeContinuousOperations", 1m)));
        RawReportDataMap sheet = CreateRawReport(("StockholdersEquity", 1000m));
        sheet.Currency = "USD";
        report.AddAnnualBalanceSheet(Fy2022, sheet);
        report.ProcessReports(new List<string>());

        CompanyInput input = ScoringInputAdapter.Build(report, "CAD", group: null, new AggregationRules());

        Assert.Equal("USD", input.ReportingCurrency);
        Assert.Equal("TST", input.CompanyKey);
        Assert.Equal(CoreFinancialGroup.None, input.Group);
        Assert.Empty(input.FinancialYears);
    }

    [Fact]
    public void Build_WhenNoCurrencyIsTagged_UsesTheListingCurrency() {
        // Raw reports stored before X1 have no currency tag: tsx converted nothing, and neither does the core.
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2022, ownerEarnings: 10m, retainedEarnings: 100m);
        report.ProcessReports(new List<string>());

        Assert.Equal("USD", ScoringInputAdapter.Build(report, "usd", group: null, new AggregationRules()).ReportingCurrency);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Build_WhenTheListingCurrencyIsBlank_Throws(string listingCurrency) {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2022, ownerEarnings: 10m, retainedEarnings: 100m);
        report.ProcessReports(new List<string>());

        _ = Assert.Throws<ArgumentException>(() => ScoringInputAdapter.Build(report, listingCurrency, group: null, new AggregationRules()));
    }
}
