using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Input;
using tsx_aggregator.models;
using Xunit;
using static tsx_aggregator.tests.TestDataFactory;

namespace tsx_aggregator.tests;

/// <summary>
/// The shared core adapter's years (Shared Scoring LLD 14.1, T4a): which annual statements are passed as years (V12,
/// V12b), their validity for net cash flow (V9) and owner earnings (V8), their figures, and the newest report date.
/// </summary>
public class ScoringInputAdapterYearsTests {
    private static readonly DateOnly Fy2022 = new(2022, 12, 31);
    private static readonly DateOnly Fy2023 = new(2023, 12, 31);
    private static readonly DateOnly Fy2024 = new(2024, 12, 31);

    private static CompanyReport NewReport() => new("TST", "Test Co", "TSX", 1000);

    private static void Process(CompanyReport report) => report.ProcessReports(new List<string>());

    /// <summary>A full annual set whose cash-flow statement has operating figures and a cash change.</summary>
    private static void AddAnnualSet(CompanyReport report, DateOnly date, decimal operatingCashFlow = 100m) {
        report.AddAnnualBalanceSheet(date, CreateRawReport(("StockholdersEquity", 1000m), ("RetainedEarnings", 500m)));
        report.AddAnnualCashFlowStatement(date, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 80m), ("OperatingCashFlow", operatingCashFlow), ("ChangesInCash", 5m)));
        report.AddAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", 80m)));
    }

    private static List<DateOnly> YearEnds(IReadOnlyList<AnnualYear> years) {
        List<DateOnly> ends = new();
        foreach (AnnualYear year in years)
            ends.Add(year.YearEnd);
        return ends;
    }

    [Theory]
    [InlineData(120, 120)] // cash received for a business sold (core v1.3.0, Q-32: out of net cash flow)
    [InlineData(-50, 0)]   // negative: cash disposed with it or a mis-tagged acquisition, not proceeds (CCA 2022)
    public void Years_WhenACashFlowReportsASaleOfBusiness_PassesTheProceedsNeverNegative(int saleOfBusiness, int expected) {
        CompanyReport report = NewReport();
        report.AddAnnualBalanceSheet(Fy2024, CreateRawReport(("StockholdersEquity", 1000m)));
        report.AddAnnualCashFlowStatement(Fy2024, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 80m), ("OperatingCashFlow", 100m), ("ChangesInCash", 5m), ("SaleOfBusiness", (decimal)saleOfBusiness)));
        report.AddAnnualIncomeStatement(Fy2024, CreateRawReport(("NetIncomeContinuousOperations", 80m)));
        Process(report);

        Assert.Equal(expected, Assert.Single(ScoringInputAdapter.Years(report)).BusinessSaleProceeds);
    }

    [Fact]
    public void Years_WhenNoSaleOfBusinessIsReported_PassesNoProceeds() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2024);
        Process(report);

        Assert.Equal(0m, Assert.Single(ScoringInputAdapter.Years(report)).BusinessSaleProceeds);
    }

    [Fact]
    public void Years_WhenThreeFullYears_ReturnsThemNewestFirst() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2022);
        AddAnnualSet(report, Fy2023);
        AddAnnualSet(report, Fy2024);
        Process(report);

        IReadOnlyList<AnnualYear> years = ScoringInputAdapter.Years(report);

        Assert.Equal(new[] { Fy2024, Fy2023, Fy2022 }, YearEnds(years));
    }

    [Fact]
    public void Years_WhenAStatementIsLessThan330DaysAfterTheLastThatCounted_LeavesItOut() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2023);
        AddAnnualSet(report, new DateOnly(2024, 6, 30)); // an interim report filed as annual (V12)
        AddAnnualSet(report, Fy2024);
        Process(report);

        IReadOnlyList<AnnualYear> years = ScoringInputAdapter.Years(report);

        Assert.Equal(new[] { Fy2024, Fy2023 }, YearEnds(years));
    }

    [Fact]
    public void Years_WhenAnOffMonthSetIsReplacedSoonAfterAtTheUsualMonth_LeavesItOutAndKeepsTheUsualYear() {
        // CF's case (V12b): a March year-end company with another company's 2022-12-31 set before its fiscal 2023-03-31.
        CompanyReport report = NewReport();
        AddAnnualSet(report, new DateOnly(2022, 3, 31));
        AddAnnualSet(report, new DateOnly(2022, 12, 31));
        AddAnnualSet(report, new DateOnly(2023, 3, 31));
        AddAnnualSet(report, new DateOnly(2024, 3, 31));
        Process(report);

        IReadOnlyList<AnnualYear> years = ScoringInputAdapter.Years(report);

        Assert.Equal(new[] { new DateOnly(2024, 3, 31), new DateOnly(2023, 3, 31), new DateOnly(2022, 3, 31) }, YearEnds(years));
    }

    [Fact]
    public void Years_WhenAStatementHasOperatingFiguresAndACashChange_MapsItsFigures() {
        CompanyReport report = NewReport();
        report.AddAnnualBalanceSheet(Fy2024, CreateRawReport(("StockholdersEquity", 1000m)));
        report.AddAnnualIncomeStatement(Fy2024, CreateRawReport(("NetIncomeContinuousOperations", 80m)));
        report.AddAnnualCashFlowStatement(Fy2024, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 80m), ("OperatingCashFlow", 150m), ("ChangesInCash", 12m),
            ("DepreciationAndAmortization", 40m), ("Depletion", 7m), ("DeferredTax", 3m), ("OtherNonCashItems", -2m),
            ("ChangeInWorkingCapital", -9m), ("NetIssuancePaymentsOfDebt", 25m), ("NetCommonStockIssuance", -11m),
            ("NetPreferredStockIssuance", 4m), ("CashDividendsPaid", -30m)));
        Process(report);

        AnnualYear year = Assert.Single(ScoringInputAdapter.Years(report));

        Assert.True(year.ValidForNetCashFlow);
        Assert.True(year.ValidForOwnerEarnings);
        Assert.Equal(80m, year.NetIncome);
        Assert.Equal(150m, year.ReportedOperatingCashFlow);
        Assert.Equal(40m, year.DepreciationAndAmortization);
        Assert.Equal(7m, year.Depletion);
        Assert.Equal(3m, year.DeferredTax);
        Assert.Equal(-2m, year.OtherNonCash);
        Assert.Equal(-9m, year.WorkingCapitalChange);
        Assert.Equal(12m, year.ChangeInCash);
        Assert.Equal(25m, year.NetDebtIssuance);
        Assert.Equal(-11m, year.NetCommonIssuance);
        Assert.Equal(4m, year.NetPreferredIssuance);
        Assert.Equal(30m, year.DividendsPaid); // as Abs: the core wants dividends ≥ 0 (LLD 4.2)
    }

    [Fact]
    public void Years_WhenAStatementHasOperatingFiguresButNoCashChange_IsValidForNetCashFlowWithAZeroChange() {
        // V9: the provider leaves a zero change out for companies that hold no cash.
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2024, CreateRawReport(("OperatingCashFlow", 150m)));
        Process(report);

        AnnualYear year = Assert.Single(ScoringInputAdapter.Years(report));

        Assert.True(year.ValidForNetCashFlow);
        Assert.Equal(0m, year.ChangeInCash);
        Assert.Null(year.NetIncome);
        Assert.Equal(150m, year.ReportedOperatingCashFlow);
    }

    [Fact]
    public void Years_WhenAStatementIsNearlyEmpty_IsValidForNeither() {
        // V8 and V9: neither operating cash flow, net income nor a cash change.
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2024, CreateRawReport(("CashDividendsPaid", -5m)));
        Process(report);

        AnnualYear year = Assert.Single(ScoringInputAdapter.Years(report));

        Assert.False(year.ValidForNetCashFlow);
        Assert.False(year.ValidForOwnerEarnings);
        Assert.Null(year.ChangeInCash);
        Assert.Null(year.ReportedOperatingCashFlow);
    }

    [Fact]
    public void Years_WhenAStatementHasACashChangeButNoOperatingFigures_IsValidForNetCashFlowOnly() {
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2024, CreateRawReport(("ChangesInCash", -20m)));
        Process(report);

        AnnualYear year = Assert.Single(ScoringInputAdapter.Years(report));

        Assert.True(year.ValidForNetCashFlow);
        Assert.False(year.ValidForOwnerEarnings);
        Assert.Equal(-20m, year.ChangeInCash);
    }

    [Fact]
    public void Years_WhenNetIncomeIsOnlyOnTheIncomeStatement_TakesItFromThere() {
        CompanyReport report = NewReport();
        report.AddAnnualIncomeStatement(Fy2024, CreateRawReport(("NetIncomeContinuousOperations", 66m)));
        report.AddAnnualCashFlowStatement(Fy2024, CreateRawReport(("ChangesInCash", 1m)));
        Process(report);

        AnnualYear year = Assert.Single(ScoringInputAdapter.Years(report));

        Assert.Equal(66m, year.NetIncome);
        Assert.True(year.ValidForOwnerEarnings);
    }

    [Fact]
    public void NewestReportDate_WhenAQuarterFollowsTheLatestYear_IsTheQuarter() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2023);
        AddAnnualSet(report, Fy2024);
        report.AddNonAnnualBalanceSheet(new DateOnly(2025, 6, 30), CreateRawReport(("StockholdersEquity", 1100m)));
        Process(report);

        Assert.Equal(new DateOnly(2025, 6, 30), ScoringInputAdapter.NewestReportDate(report));
    }

    [Fact]
    public void NewestReportDate_WhenOnlyAnnualReports_IsTheNewestOfAnyAnnualStatement() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2023);
        report.AddAnnualIncomeStatement(Fy2024, CreateRawReport(("NetIncomeContinuousOperations", 80m)));
        Process(report);

        Assert.Equal(Fy2024, ScoringInputAdapter.NewestReportDate(report));
    }

    [Fact]
    public void NewestReportDate_WhenTheNewestStatementIsOneV12Dropped_IsThatStatement() {
        // M-17 (g)'s definition: every current report, V12's drops included.
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2024);
        report.AddAnnualCashFlowStatement(new DateOnly(2025, 4, 30), CreateRawReport(("OperatingCashFlow", 9m)));
        Process(report);

        Assert.Equal(new[] { Fy2024 }, YearEnds(ScoringInputAdapter.Years(report)));
        Assert.Equal(new DateOnly(2025, 4, 30), ScoringInputAdapter.NewestReportDate(report));
    }

    [Fact]
    public void NewestReportDate_WhenThereAreNoReports_IsNull() {
        CompanyReport report = NewReport();
        Process(report);

        Assert.Null(ScoringInputAdapter.NewestReportDate(report));
        Assert.Empty(ScoringInputAdapter.Years(report));
    }

    [Fact]
    public void Years_WhenTheReportWasNotProcessed_Throws() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2024);

        _ = Assert.Throws<InvalidOperationException>(() => ScoringInputAdapter.Years(report));
        _ = Assert.Throws<InvalidOperationException>(() => ScoringInputAdapter.NewestReportDate(report));
    }
}
