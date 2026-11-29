using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Options;
using tsx_aggregator.models;

using static tsx_aggregator.tests.TestDataFactory;

namespace tsx_aggregator.tests;

/// <summary>
/// B11: return on equity over matched annual years with average equity per year (decisions 8 and 24), through
/// <see cref="CompanyReport"/>'s public surface and, end to end, the processed JSON and
/// <see cref="CompanyFullDetailReport"/>. Real sign conventions: CashDividendsPaid positive, NetPPEPurchaseAndSale
/// negative for an outflow.
/// </summary>
public class CompanyReportRoeTests {
    private static readonly DateOnly Fy2019 = new(2019, 12, 31);
    private static readonly DateOnly Fy2020 = new(2020, 12, 31);
    private static readonly DateOnly Fy2021 = new(2021, 12, 31);
    private static readonly DateOnly Fy2022 = new(2022, 12, 31);
    private static readonly DateOnly Q2Fy2022 = new(2022, 6, 30);

    private static CompanyReport NewReport() => new("TST", "Test Co", "TSX", 1000);

    private static CompanyReport Process(CompanyReport report) {
        report.ProcessReports(new List<string>());
        return report;
    }

    /// <summary>
    /// An annual year: cash flow with net cash flow <paramref name="netCashFlow"/> (no debt or stock issuance),
    /// dividends, owner earnings = net income - 10 of capex, and a matching income statement. A null equity means no
    /// balance sheet for the year; <paramref name="balanceSheetWithoutEquity"/> adds one without StockholdersEquity.
    /// </summary>
    private static void AddYear(
        CompanyReport report, DateOnly date, decimal? equity, decimal netCashFlow = 100m, decimal dividends = 20m,
        decimal netIncome = 110m, bool balanceSheetWithoutEquity = false, bool hasCapEx = true) {
        RawReportDataMap cashFlow = CreateRawReport(
            ("NetIncomeFromContinuingOperations", netIncome),
            ("ChangesInCash", netCashFlow),
            ("NetIssuancePaymentsOfDebt", 0m),
            ("NetCommonStockIssuance", 0m),
            ("NetPreferredStockIssuance", 0m),
            ("ChangeInWorkingCapital", 0m),
            ("CashDividendsPaid", dividends));
        if (hasCapEx)
            cashFlow["NetPPEPurchaseAndSale"] = -10m;
        else
            cashFlow["DepreciationAndAmortization"] = 50m; // D&A without capex: not an owner-earnings year (decision 15)
        report.AddAnnualCashFlowStatement(date, cashFlow);
        report.AddAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", netIncome)));
        AddBalanceSheet(report, date, equity, balanceSheetWithoutEquity);
    }

    private static void AddBalanceSheet(CompanyReport report, DateOnly date, decimal? equity, bool withoutEquity = false) {
        if (equity is decimal e)
            report.AddAnnualBalanceSheet(date, CreateRawReport(("StockholdersEquity", e)));
        else if (withoutEquity)
            report.AddAnnualBalanceSheet(date, CreateRawReport(("CurrentAssets", 1m)));
    }

    /// <summary>Equity at the latest quarter, which ROE must never use.</summary>
    private static void AddQuarter(CompanyReport report, DateOnly date, decimal equity) {
        report.AddNonAnnualCashFlowStatement(date, CreateRawReport(("ChangesInCash", 1m)));
        report.AddNonAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", 1m)));
        report.AddNonAnnualBalanceSheet(date, CreateRawReport(("StockholdersEquity", equity)));
    }

    /// <summary>
    /// The detail report as the API now builds it (T8a): the adapter and the shared core's Aggregate on the report, then
    /// Evaluate at $10 a share and the report from its score.
    /// </summary>
    private static CompanyFullDetailReport DetailOf(
        CompanyReport report,
        int roeConsistencyMinYears = ScoringOptions.DefaultRoeConsistencyMinYears,
        int roeConsistencyWindowYears = ScoringOptions.DefaultRoeConsistencyWindowYears,
        int roeConsistencyMinUsableYears = ScoringOptions.DefaultRoeConsistencyMinUsableYears) {
        InnoAndLogic.Scoring.Rules.Common.Result<CompanyFigures> figures =
            ScoringInputAdapter.BuildFigures(report, "TST", sector: null, industry: null, new AggregationRules());
        _ = figures.IsSuccess.Should().BeTrue(figures.ErrorMessage);
        var scoring = new ScoringOptions {
            RoeConsistencyMinYears = roeConsistencyMinYears, RoeConsistencyWindowYears = roeConsistencyWindowYears,
            RoeConsistencyMinUsableYears = roeConsistencyMinUsableYears,
        };
        return ScoredReports.Report(figures.Value!, ScoredReports.Listing("TST", "Test Co", shares: report.CurNumShares), scoring);
    }

    [Fact]
    public void Roe_EndToEnd_DetailReportServesTheMatchedYearsRatio() {
        var report = NewReport();
        AddBalanceSheet(report, Fy2019, 800m);
        AddYear(report, Fy2020, 1000m, netCashFlow: 100m, dividends: 20m, netIncome: 110m);
        AddYear(report, Fy2021, 1200m, netCashFlow: 150m, dividends: 30m, netIncome: 160m);
        AddQuarter(report, Q2Fy2022, 5000m);

        CompanyFullDetailReport detail = DetailOf(Process(report));

        // 300 / 2000 = 15%, 250 / 2000 = 12.5%. The old formula divided the averages (125 each) by the
        // latest quarter's 5000: 2.5%, both failing.
        _ = detail.ReturnOnEquity_FromCashFlow.Should().Be(0.15M);
        _ = detail.ReturnOnEquity_FromOwnerEarnings.Should().Be(0.125M);
        _ = detail.DoesPassCheck_ROE_FromCashFlow_BigEnough.Should().Be(CheckResult.Pass);
        _ = detail.DoesPassCheck_ROE_FromOwnerEarnings_BigEnough.Should().Be(CheckResult.Pass);
    }

    [Fact]
    public void Roe_SummedEquityNotPositive_FailsEvenWithAPositiveRatio() {
        var report = NewReport();
        AddYear(report, Fy2020, -1000m, netCashFlow: -100m, dividends: 0m, netIncome: -90m);
        AddYear(report, Fy2021, -1200m, netCashFlow: -150m, dividends: 0m, netIncome: -140m);

        CompanyFullDetailReport detail = DetailOf(Process(report));

        // Negative / negative is a positive ratio, but Σ equity ≤ 0 fails (B7 rule, decision 8).
        _ = detail.ReturnOnEquity_FromCashFlow.Should().BePositive();
        _ = detail.DoesPassCheck_ROE_FromCashFlow_BigEnough.Should().Be(CheckResult.Fail);
        _ = detail.DoesPassCheck_ROE_FromOwnerEarnings_BigEnough.Should().Be(CheckResult.Fail);
    }

    #region C16 - ROE (OE) consistency, decision 28

    /// <summary>
    /// Annual years ending 2016..(2016 + count - 1), equity 1000 throughout (so average equity 1000 from the second
    /// year), owner earnings = roe x 1000 + 10 capex in each year (net income roe x 1000 + 10, capex 10).
    /// </summary>
    private static CompanyReport ReportWithYearlyRoe(params decimal[] roes) {
        var report = NewReport();
        AddBalanceSheet(report, new DateOnly(2015, 12, 31), 1000m);
        for (int i = 0; i < roes.Length; i++)
            AddYear(report, new DateOnly(2016 + i, 12, 31), 1000m, netIncome: roes[i] * 1000m + 10m);
        return Process(report);
    }

    [Fact]
    public void RoeConsistency_FourOfLastFiveOverTenPercent_Passes() {
        // Oldest first; the last five are 12%, 5%, 15%, 11%, 20%: four over 10%. The oldest (1%) is outside the window.
        CompanyFullDetailReport detail = DetailOf(ReportWithYearlyRoe(0.01m, 0.12m, 0.05m, 0.15m, 0.11m, 0.20m));

        _ = detail.RoeOwnerEarningsYearsAbove10.Should().Be(4);
        _ = detail.DoesPassCheck_ROE_FromOwnerEarnings_Consistent.Should().Be(CheckResult.Pass);
        _ = detail.AllChecks.Should().HaveCount(16);
    }

    [Fact]
    public void RoeConsistency_ThreeOfLastFive_Fails() {
        CompanyFullDetailReport detail = DetailOf(ReportWithYearlyRoe(0.12m, 0.05m, 0.15m, 0.09m, 0.20m));

        _ = detail.RoeOwnerEarningsYearsAbove10.Should().Be(3);
        _ = detail.DoesPassCheck_ROE_FromOwnerEarnings_Consistent.Should().Be(CheckResult.Fail);
    }

    [Fact]
    public void RoeConsistency_WhenAYearIsExactlyTenPercent_CountsIt() {
        // The shared core's "≥ 10%" (C-16), as checks 14 and 15; tsx's own rule was "> 10%" until T8a.
        CompanyFullDetailReport detail = DetailOf(ReportWithYearlyRoe(0.12m, 0.05m, 0.15m, 0.10m, 0.20m));

        Assert.Equal(4, detail.RoeOwnerEarningsYearsAbove10);
        Assert.Equal(CheckResult.Pass, detail.DoesPassCheck_ROE_FromOwnerEarnings_Consistent);
    }

    [Theory]
    // Fewer usable years than the window: one miss allowed, like 4 of 5 (decision 28, refined).
    [InlineData(new[] { 0.20, 0.05, 0.20, 0.20 }, 3, 4, CheckResult.Pass)]   // 3 of 4
    [InlineData(new[] { 0.20, 0.05, 0.05, 0.20 }, 2, 4, CheckResult.Fail)]   // 2 of 4
    [InlineData(new[] { 0.20, 0.05, 0.20 }, 2, 3, CheckResult.Pass)]         // 2 of 3
    [InlineData(new[] { 0.05, 0.05, 0.20 }, 1, 3, CheckResult.Fail)]         // 1 of 3
    public void RoeConsistency_FewerUsableYearsThanTheWindow_AllowsOneMiss(
        double[] roes, int expectedAbove, int expectedConsidered, CheckResult expected) {
        CompanyFullDetailReport detail = DetailOf(ReportWithYearlyRoe([.. roes.Select(r => (decimal)r)]));

        _ = detail.RoeOwnerEarningsYearsAbove10.Should().Be(expectedAbove);
        _ = detail.RoeOwnerEarningsYearsConsidered.Should().Be(expectedConsidered);
        _ = detail.DoesPassCheck_ROE_FromOwnerEarnings_Consistent.Should().Be(expected);
    }

    [Fact]
    public void RoeConsistency_FewerThanThreeUsableYears_IsNotAvailable() {
        CompanyFullDetailReport detail = DetailOf(ReportWithYearlyRoe(0.20m, 0.20m));

        _ = detail.RoeOwnerEarningsYearsAbove10.Should().BeNull();
        _ = detail.RoeOwnerEarningsYearsConsidered.Should().BeNull();
        _ = detail.DoesPassCheck_ROE_FromOwnerEarnings_Consistent.Should().Be(CheckResult.NotAvailable);
    }

    [Fact]
    public void RoeConsistency_UsesTheSettings() {
        CompanyReport report = ReportWithYearlyRoe(0.12m, 0.05m, 0.15m, 0.09m, 0.20m);

        _ = DetailOf(report, roeConsistencyMinYears: 3).DoesPassCheck_ROE_FromOwnerEarnings_Consistent.Should().Be(CheckResult.Pass);
        _ = DetailOf(report, roeConsistencyMinYears: 2, roeConsistencyWindowYears: 2, roeConsistencyMinUsableYears: 2)
            .DoesPassCheck_ROE_FromOwnerEarnings_Consistent.Should().Be(CheckResult.Fail); // 20%, 9%: one at 10% or more
        CompanyReport twoYears = ReportWithYearlyRoe(0.20m, 0.20m);
        _ = DetailOf(twoYears, roeConsistencyMinUsableYears: 2)
            .DoesPassCheck_ROE_FromOwnerEarnings_Consistent.Should().Be(CheckResult.Pass); // 2 of 2, needs 1
    }

    #endregion
}
