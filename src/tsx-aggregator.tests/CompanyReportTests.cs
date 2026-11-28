using System;
using System.Collections.Generic;
using FluentAssertions;
using tsx_aggregator.models;

using static tsx_aggregator.tests.TestDataFactory;

namespace tsx_aggregator.tests;

/// <summary>
/// Tests for <see cref="CompanyReport"/> processing, through its public surface
/// (CashFlowItem is internal). Fixtures follow the real raw-data sign conventions
/// (Scoring Bug Fix Plan, section 2).
/// </summary>
public class CompanyReportTests {
    private static readonly DateOnly Fy2020 = new(2020, 12, 31);
    private static readonly DateOnly Fy2021 = new(2021, 12, 31);

    private static CompanyReport NewReport() => new("TST", "Test Co", "TSX", 1000);

    private static CompanyReport Process(CompanyReport report) {
        report.ProcessReports(new List<string>());
        return report;
    }

    #region B3 - debt fallback

    [Fact]
    public void NetCashFlow_NoDebtCashFlowKeys_FallsBackToBalanceSheetDebtChange() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("ChangesInCash", 200m)));
        report.AddAnnualBalanceSheet(Fy2020, CreateRawReport(("LongTermDebt", 100m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("LongTermDebt", 150m)));

        _ = Process(report);

        // Debt went 100 -> 150: 50 of the cash came from issuing debt, so it is removed.
        _ = report.AverageNetCashFlow.Should().Be(150m);
    }

    [Fact]
    public void NetCashFlow_NoDebtCashFlowKeys_DebtRepaid_AddsRepaymentBack() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("ChangesInCash", 200m)));
        report.AddAnnualBalanceSheet(Fy2020, CreateRawReport(("LongTermDebtAndCapitalLeaseObligation", 150m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("LongTermDebtAndCapitalLeaseObligation", 100m)));

        _ = Process(report);

        _ = report.AverageNetCashFlow.Should().Be(250m);
    }

    [Fact]
    public void NetCashFlow_DebtCashFlowKeyPresent_IgnoresBalanceSheets() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("ChangesInCash", 200m),
            ("NetIssuancePaymentsOfDebt", 30m)));
        report.AddAnnualBalanceSheet(Fy2020, CreateRawReport(("LongTermDebt", 100m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("LongTermDebt", 150m)));

        _ = Process(report);

        _ = report.AverageNetCashFlow.Should().Be(170m);
    }

    [Fact]
    public void NetCashFlow_NoDebtKeysAnywhere_NoDebtAdjustment() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("ChangesInCash", 200m)));
        report.AddAnnualBalanceSheet(Fy2020, CreateRawReport(("LongTermDebt", 100m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("CurrentAssets", 10m)));

        _ = Process(report);

        _ = report.AverageNetCashFlow.Should().Be(200m);
    }

    #endregion

    #region B1 + B2 + B10 - owner earnings

    /// <summary>
    /// Owner earnings of a single annual cash-flow statement with net income 100 plus the given fields.
    /// Sign conventions as in the raw data: NetPPEPurchaseAndSale and PurchaseOfPPE are negative outflows,
    /// SaleOfPPE and CapitalExpenditureReported are positive, a negative ChangeInWorkingCapital means
    /// working capital increased.
    /// </summary>
    private static decimal? OwnerEarningsOf(params (string Key, decimal Value)[] fields) {
        var cashFlow = CreateRawReport(fields);
        cashFlow["NetIncomeFromContinuingOperations"] = 100m;
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, cashFlow);
        return Process(report).AverageOwnerEarnings;
    }

    [Fact]
    public void OwnerEarnings_AddsBackDepreciation_SubtractsCapEx_AddsWorkingCapitalChange() {
        // B1: 100 + 20 - 30 - 5, not plain net income.
        _ = OwnerEarningsOf(
            ("Depreciation", 20m),
            ("NetPPEPurchaseAndSale", -30m),
            ("ChangeInWorkingCapital", -5m))
            .Should().Be(85m);
    }

    [Fact]
    public void OwnerEarnings_AllComponents() {
        // 100 + 20 (D&A) + 3 (depletion) + 4 (deferred tax) + 6 (other non-cash) - 30 (capex) - 5 (WC increase)
        _ = OwnerEarningsOf(
            ("DepreciationAndAmortization", 20m),
            ("Depletion", 3m),
            ("DeferredTax", 4m),
            ("OtherNonCashItems", 6m),
            ("NetPPEPurchaseAndSale", -30m),
            ("ChangeInWorkingCapital", -5m))
            .Should().Be(98m);
    }

    // V8: a year with neither operating cash flow nor net income says nothing about earnings. It used to count as
    // minus its capex (Loblaw 2021: -1,182M).

    [Fact]
    public void OwnerEarnings_YearWithoutOperatingCashFlowOrNetIncome_IsLeftOut() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(("NetPPEPurchaseAndSale", -30m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("OperatingCashFlow", 100m), ("NetPPEPurchaseAndSale", -10m)));

        _ = Process(report).AverageOwnerEarnings.Should().Be(90m, "not (90 - 30) / 2");
    }

    [Fact]
    public void OwnerEarnings_OnlyYearsWithoutOperatingCashFlowOrNetIncome_IsNull() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("Depreciation", 20m), ("NetPPEPurchaseAndSale", -30m)));

        _ = Process(report).AverageOwnerEarnings.Should().BeNull();
    }

    [Fact]
    public void OwnerEarnings_NetIncomeWithoutOperatingCashFlow_StillCounts() {
        // KPT never has operating cash flow, but has net income: the rebuild is all there is.
        _ = OwnerEarningsOf(("NetPPEPurchaseAndSale", -30m)).Should().Be(70m);
    }

    [Fact]
    public void OwnerEarnings_YearWithoutOperatingCashFlowOrNetIncome_IsNotARoeYear() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(("NetPPEPurchaseAndSale", -30m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("OperatingCashFlow", 100m), ("NetPPEPurchaseAndSale", -10m)));
        report.AddAnnualBalanceSheet(Fy2020, CreateRawReport(("StockholdersEquity", 400m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("StockholdersEquity", 600m)));

        _ = Process(report).RoeOwnerEarningsByYear.Should().ContainSingle().Which.YearEnd.Should().Be(Fy2021);
    }

    // V1: owner earnings are the reported operating cash flow minus capex. Rebuilding it from parts missed every line
    // outside the key list: IFRS statements add back the whole tax expense (tagged DeferredTax) and subtract the taxes
    // paid on a line the model never read (TBL: 101M a year against 69M reported, minus capex).

    [Fact]
    public void OwnerEarnings_UseReportedOperatingCashFlow_MinusCapEx() {
        _ = OwnerEarningsOf(
            ("CashFlowFromContinuingOperatingActivities", 80m),
            ("OperatingCashFlow", 80m),
            ("DepreciationAndAmortization", 20m),
            ("DeferredTax", 25m), // the whole tax expense; taxes paid (25) are on a line not read
            ("NetPPEPurchaseAndSale", -30m))
            .Should().Be(50m); // not 100 + 20 + 25 - 30 = 115
    }

    [Fact]
    public void OwnerEarnings_PreferTotalOperatingCashFlow_OverContinuingOperations() {
        // V1b: capex covers the whole company, discontinued operations included. TECK 2023: continuing -563M,
        // total 4,084M, capex 3,885M.
        _ = OwnerEarningsOf(
            ("CashFlowFromContinuingOperatingActivities", 70m),
            ("OperatingCashFlow", 90m),
            ("NetPPEPurchaseAndSale", -10m))
            .Should().Be(80m);
    }

    [Fact]
    public void OwnerEarnings_FallBackToContinuingOperationsCashFlow() {
        _ = OwnerEarningsOf(
            ("CashFlowFromContinuingOperatingActivities", 70m),
            ("NetPPEPurchaseAndSale", -10m))
            .Should().Be(60m);
    }

    [Fact]
    public void OwnerEarnings_ReportedOperatingCashFlow_AlsoDrivesRoeFromOwnerEarnings() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("OperatingCashFlow", 60m),
            ("DeferredTax", 25m),
            ("NetPPEPurchaseAndSale", -10m)));
        report.AddAnnualBalanceSheet(Fy2020, CreateRawReport(("StockholdersEquity", 400m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("StockholdersEquity", 600m)));

        _ = Process(report);

        _ = report.RoeOwnerEarningsNumerator.Should().Be(50m);
    }

    // B2: capex is total net capex, -NetPPEPurchaseAndSale, with fallbacks
    // PurchaseOfPPE + SaleOfPPE -> PurchaseOfPPE -> -CapitalExpenditureReported (decision 1).

    [Fact]
    public void OwnerEarnings_CapEx_PrefersNetPPEPurchaseAndSale_OverCapitalExpenditureReported() {
        _ = OwnerEarningsOf(
            ("NetPPEPurchaseAndSale", -30m),
            ("PurchaseOfPPE", -35m),
            ("SaleOfPPE", 5m),
            ("CapitalExpenditureReported", 99m))
            .Should().Be(70m);
    }

    // V2: the latest year is the newest annual cash-flow statement, if it is a full year, not old, and counts for
    // owner earnings. Otherwise there is none: no stepping back to an older year.

    private static RawReportDataMap YearWithOwnerEarnings(decimal ownerEarnings) =>
        CreateRawReport(("OperatingCashFlow", ownerEarnings + 10m), ("NetPPEPurchaseAndSale", -10m));

    /// <summary>Owner earnings of 90 in 2021 and 40 in 2022.</summary>
    private static CompanyReport TwoYearReport() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, YearWithOwnerEarnings(90m));
        report.AddAnnualCashFlowStatement(Fy2022, YearWithOwnerEarnings(40m));
        return report;
    }

    [Fact]
    public void LatestOwnerEarnings_IsTheNewestAnnualStatement() {
        CompanyReport report = Process(TwoYearReport());

        _ = report.LatestOwnerEarnings.Should().Be(40m);
        _ = report.AverageOwnerEarnings.Should().Be(65m);
    }

    [Fact]
    public void LatestOwnerEarnings_OnlyOneStatement_IsThatOne() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, YearWithOwnerEarnings(90m));
        _ = Process(report).LatestOwnerEarnings.Should().Be(90m);
    }

    [Fact]
    public void LatestOwnerEarnings_NoStatements_IsNull() {
        _ = Process(NewReport()).LatestOwnerEarnings.Should().BeNull();
    }

    [Fact]
    public void LatestOwnerEarnings_AfterLimitingPPESales() {
        // V7 comes first: a one-off sale in the latest year is not earnings there either.
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m)));
        report.AddAnnualCashFlowStatement(Fy2022, CreateRawReport(
            ("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m), ("SaleOfPPE", 600m)));
        _ = Process(report).LatestOwnerEarnings.Should().Be(100m);
    }

    public static TheoryData<string> NewerReports => [
        "non-annual cash flow", "non-annual income", "non-annual balance sheet", "annual income", "annual balance sheet"];

    private static void AddNewerReport(CompanyReport report, string kind, DateOnly date) {
        RawReportDataMap data = CreateRawReport(("Revenue", 1m));
        switch (kind) {
            case "non-annual cash flow": report.AddNonAnnualCashFlowStatement(date, data); break;
            case "non-annual income": report.AddNonAnnualIncomeStatement(date, data); break;
            case "non-annual balance sheet": report.AddNonAnnualBalanceSheet(date, data); break;
            case "annual income": report.AddAnnualIncomeStatement(date, data); break;
            default: report.AddAnnualBalanceSheet(date, data); break;
        }
    }

    [Theory]
    [MemberData(nameof(NewerReports))]
    public void LatestOwnerEarnings_ReportsTooMuchNewer_IsNull(string kind) {
        // An annual statement is missing (BNT, SDE: newest annual 2024-12-31, quarterly reports into 2026).
        CompanyReport report = TwoYearReport();
        AddNewerReport(report, kind, Fy2022.AddDays(461));
        _ = Process(report).LatestOwnerEarnings.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(NewerReports))]
    public void LatestOwnerEarnings_ReportsNotTooMuchNewer_Counts(string kind) {
        CompanyReport report = TwoYearReport();
        AddNewerReport(report, kind, Fy2022.AddDays(460));
        _ = Process(report).LatestOwnerEarnings.Should().Be(40m);
    }

    [Fact]
    public void LatestOwnerEarnings_NewestYearWithoutCapEx_IsNull() {
        // SU 2025: depreciation but no capex key. The year before is not the latest year.
        CompanyReport report = TwoYearReport();
        report.AddAnnualCashFlowStatement(Fy2022.AddYears(1), CreateRawReport(("OperatingCashFlow", 300m), ("Depreciation", 20m)));
        _ = Process(report).LatestOwnerEarnings.Should().BeNull();
    }

    [Fact]
    public void LatestOwnerEarnings_NewestYearWithoutOperatingCashFlowOrNetIncome_IsNull() {
        CompanyReport report = TwoYearReport();
        report.AddAnnualCashFlowStatement(Fy2022.AddYears(1), CreateRawReport(("NetPPEPurchaseAndSale", -30m)));
        _ = Process(report).LatestOwnerEarnings.Should().BeNull();
    }

    // V12: the provider files some annual statements that are not a full year: the same report under two dates (DOO,
    // DTOL), interim reports (CPKR, PCA), and another company's (IMG). A statement counts only if it is at least 330 days
    // after the last one that counted.

    [Theory]
    [InlineData(330, true)]
    [InlineData(329, false)]
    [InlineData(31, false)]
    public void AnnualStatements_CountOnlyAFullYearAfterTheLastOneThatCounted(int daysAfterTheYearBefore, bool counts) {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("OperatingCashFlow", 100m), ("NetPPEPurchaseAndSale", -10m), ("ChangesInCash", 50m), ("CashDividendsPaid", 8m)));
        report.AddAnnualCashFlowStatement(Fy2021.AddDays(daysAfterTheYearBefore), CreateRawReport(
            ("OperatingCashFlow", 50m), ("NetPPEPurchaseAndSale", -10m), ("ChangesInCash", 20m), ("CashDividendsPaid", 2m)));

        _ = Process(report);

        _ = report.AverageOwnerEarnings.Should().Be(counts ? 65m : 90m);
        _ = report.AverageNetCashFlow.Should().Be(counts ? 35m : 50m);
        _ = report.AverageDividendsPaid.Should().Be(counts ? 5m : 8m);
        _ = report.CurDividendsPaid.Should().Be(counts ? 2m : 8m);
        _ = report.LatestOwnerEarnings.Should().Be(counts ? 40m : 90m);
        _ = report.LatestNetCashFlow.Should().Be(counts ? 20m : 50m);
        _ = report.NumAnnualProcessedCashFlowReports.Should().Be(counts ? 2 : 1);
    }

    [Fact]
    public void AnnualStatements_DistanceIsFromTheLastOneThatCounted_NotFromADroppedOne() {
        // IMG: its own statements at year end, another company's on 2025-04-30, 2026-01-31 and 2026-04-30.
        var report = NewReport();
        report.AddAnnualCashFlowStatement(new(2024, 12, 31), YearWithOwnerEarnings(10m));
        report.AddAnnualCashFlowStatement(new(2025, 4, 30), YearWithOwnerEarnings(1000m));
        report.AddAnnualCashFlowStatement(new(2025, 12, 31), YearWithOwnerEarnings(30m)); // 245 days after the dropped one
        report.AddAnnualCashFlowStatement(new(2026, 1, 31), YearWithOwnerEarnings(1000m));
        report.AddAnnualCashFlowStatement(new(2026, 4, 30), YearWithOwnerEarnings(1000m));

        _ = Process(report);

        _ = report.AverageOwnerEarnings.Should().Be(20m);
        _ = report.LatestOwnerEarnings.Should().Be(30m);
    }

    [Fact]
    public void AnnualStatements_NotAFullYear_IsNotARoeYear() {
        var report = NewReport();
        foreach ((DateOnly date, decimal ownerEarnings) in new[] { (Fy2020, 100m), (Fy2021, 100m), (Fy2021.AddDays(31), 900m) }) {
            report.AddAnnualCashFlowStatement(date, YearWithOwnerEarnings(ownerEarnings));
            report.AddAnnualBalanceSheet(date, CreateRawReport(("StockholdersEquity", 1000m)));
        }

        _ = Process(report);

        _ = report.RoeOwnerEarningsByYear.Should().HaveCount(2).And.OnlyContain(y => y.YearEnd <= Fy2021);
        _ = report.RoeOwnerEarningsNumerator.Should().Be(200m);
        _ = report.RoeCashFlowEquity.Should().Be(2000m);
    }

    [Fact]
    public void AnnualStatements_NotAFullYear_IsNotInTheMedianOfPPESales() {
        // V7's limit is the median over the years that count: 0, not 100.
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m)));
        report.AddAnnualCashFlowStatement(Fy2020.AddDays(31), CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m), ("SaleOfPPE", 100m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m)));
        report.AddAnnualCashFlowStatement(Fy2022, CreateRawReport(("OperatingCashFlow", 200m), ("PurchaseOfPPE", -100m), ("SaleOfPPE", 100m)));
        _ = Process(report).AverageOwnerEarnings.Should().Be(100m);
    }

    [Fact]
    public void AnnualStatements_NotAFullYear_AStatementThatCountsCanStillBeTooOldForTheLatestYear() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, YearWithOwnerEarnings(90m));
        report.AddAnnualCashFlowStatement(Fy2021.AddDays(90), YearWithOwnerEarnings(40m));
        AddNewerReport(report, "non-annual balance sheet", Fy2021.AddDays(461));
        _ = Process(report).LatestOwnerEarnings.Should().BeNull();
    }

    // V12b: V12 keeps the earlier of two statements under 330 days apart, so an odd set before the real year drops the
    // real year. CF (March year end): another company's 2022-12-31 set, 90 days before its fiscal 2023. OGI: a quarter
    // filed as annual (2022-11-30) before a 13-month fiscal 2023. DOO: fiscal 2023 also filed under 2022-12-31.

    /// <summary>A complete annual report set: cash flow with these owner earnings, balance sheet, income statement.</summary>
    private static void AddAnnualSet(
        CompanyReport report, DateOnly date, decimal ownerEarnings, decimal? retainedEarnings, decimal equity = 1000m) {
        report.AddAnnualCashFlowStatement(date, YearWithOwnerEarnings(ownerEarnings));
        report.AddAnnualBalanceSheet(date, retainedEarnings is decimal re
            ? CreateRawReport(("StockholdersEquity", equity), ("RetainedEarnings", re))
            : CreateRawReport(("StockholdersEquity", equity)));
        report.AddAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", 1m)));
    }

    [Theory]
    [InlineData(90, true)]
    [InlineData(329, true)]
    [InlineData(330, false)]
    public void AnnualSets_AnOddMonthSetReplacedByTheUsualYearEndSoonAfter_IsLeftOut(int daysBeforeTheUsualYearEnd, bool leftOut) {
        var fy2023 = new DateOnly(2023, 3, 31);
        DateOnly odd = fy2023.AddDays(-daysBeforeTheUsualYearEnd);
        var report = NewReport();
        AddAnnualSet(report, odd, ownerEarnings: 1000m, retainedEarnings: -500m);
        AddAnnualSet(report, fy2023, ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, fy2023.AddYears(1), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, fy2023.AddYears(2), ownerEarnings: 30m, retainedEarnings: 100m);

        _ = Process(report);

        // Left out: all three statements of that date, so it is no year and not the oldest balance sheet either
        _ = report.AverageOwnerEarnings.Should().Be(leftOut ? 20m : 265m);
        _ = report.OldestRetainedEarnings.Should().Be(leftOut ? 100m : -500m);
    }

    [Fact]
    public void AnnualSets_ALeftOutSet_IsNoAnchorForRetainedEarnings() {
        // CF: its own annual sheets have no retained earnings; the other company's 2022-12-31 sheet has. Not an estimate.
        var report = NewReport();
        AddAnnualSet(report, new(2022, 12, 31), ownerEarnings: 1000m, retainedEarnings: -500m);
        AddAnnualSet(report, new(2023, 3, 31), ownerEarnings: 10m, retainedEarnings: null);
        AddAnnualSet(report, new(2024, 3, 31), ownerEarnings: 20m, retainedEarnings: null);
        AddAnnualSet(report, new(2025, 3, 31), ownerEarnings: 30m, retainedEarnings: null);

        _ = Process(report);

        _ = report.CurRetainedEarnings.Should().BeNull();
        _ = report.CurAdjustedRetainedEarnings.Should().BeNull();
        _ = report.OldestRetainedEarnings.Should().BeNull();
    }

    [Fact]
    public void AnnualSets_AnOddMonthSetAfterTheUsualYearEnd_IsLeftToV12() {
        // CPKR, PCA: an interim report filed as the latest annual. V12 drops its cash flow; its balance sheet stays.
        var report = NewReport();
        AddAnnualSet(report, new(2023, 12, 31), ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2024, 12, 31), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2025, 9, 30), ownerEarnings: 1000m, retainedEarnings: 100m, equity: 777m);

        _ = Process(report);

        _ = report.AverageOwnerEarnings.Should().Be(15m);
        _ = report.CurTotalShareholdersEquity.Should().Be(777m);
    }

    [Fact]
    public void AnnualSets_AnOddMonthUsedTwice_IsAnOldYearEnd_LeftToV12() {
        // EQB: December until 2022, October since 2023 (304 days later). V12 keeps 2022, drops the 10-month 2023.
        var report = NewReport();
        AddAnnualSet(report, new(2021, 12, 31), ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2022, 12, 31), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2023, 10, 31), ownerEarnings: 1000m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2024, 10, 31), ownerEarnings: 30m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2025, 10, 31), ownerEarnings: 40m, retainedEarnings: 100m);

        _ = Process(report).AverageOwnerEarnings.Should().Be(25m);
    }

    [Fact]
    public void AnnualSets_AChangeOfYearEndWithOneOldYearStored_DropsTheOldYearNotTheStub() {
        // A known limit of V12b: by dates alone this looks like CF. One December year, then June since (181 days later):
        // the December year is left out and the short 2021-06 period counts. None on the 2026-11-28 data.
        var report = NewReport();
        AddAnnualSet(report, new(2020, 12, 31), ownerEarnings: 100m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2021, 6, 30), ownerEarnings: 40m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2022, 6, 30), ownerEarnings: 80m, retainedEarnings: 100m);

        _ = Process(report).AverageOwnerEarnings.Should().Be(60m);
    }

    [Fact]
    public void AnnualSets_NoUsualYearEndMonth_IsLeftToV12() {
        // CHLT, IFA: two months used equally often.
        var report = NewReport();
        AddAnnualSet(report, new(2022, 3, 31), ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2022, 12, 31), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2023, 3, 31), ownerEarnings: 1000m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2023, 12, 31), ownerEarnings: 30m, retainedEarnings: 100m);

        _ = Process(report).AverageOwnerEarnings.Should().Be(505m, "V12 alone: both Decembers are under 330 days after a March");
    }

    [Fact]
    public void AnnualSets_NoUsualYearEndMonth_AMonthUsedOnceIsLeftToV12() {
        // March and September twice each, so there is no usual month: 2021-08-31 counts (335 days after 2020-09-30) and
        // V12 drops 2022-03-31, 212 days later. With March as the usual month 2021-08-31 would be left out instead.
        var report = NewReport();
        AddAnnualSet(report, new(2018, 3, 31), ownerEarnings: 10m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2019, 9, 30), ownerEarnings: 20m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2020, 9, 30), ownerEarnings: 30m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2021, 8, 31), ownerEarnings: 40m, retainedEarnings: 100m);
        AddAnnualSet(report, new(2022, 3, 31), ownerEarnings: 1000m, retainedEarnings: 100m);

        _ = Process(report).AverageOwnerEarnings.Should().Be(25m);
    }

    // V9: a nearly empty statement (L 2021: capex, debt repayment and free cash flow, nothing else) is not a year of zero
    // net cash flow and no dividends.

    /// <summary>Net cash flow 60 and dividends 8 in 2020, then this statement in 2021.</summary>
    private static CompanyReport ReportWithSecondYear(params (string Key, decimal Value)[] secondYear) {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(
            ("OperatingCashFlow", 100m), ("ChangesInCash", 60m), ("CashDividendsPaid", 8m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(secondYear));
        return report;
    }

    [Fact]
    public void NetCashFlow_NearlyEmptyStatement_IsLeftOutOfTheAverages() {
        CompanyReport report = Process(ReportWithSecondYear(
            ("CapitalExpenditureReported", 30m), ("RepaymentOfDebt", -20m), ("FreeCashFlow", 70m)));

        _ = report.AverageNetCashFlow.Should().Be(60m, "not (60 + 0) / 2");
        _ = report.AverageDividendsPaid.Should().Be(8m);
    }

    [Fact]
    public void NetCashFlow_NearlyEmptyStatement_ItsDebtChangeFromTheBalanceSheetsDoesNotCount() {
        // RBA 2022: only depreciation in the statement; the fall in debt between the sheets counted as cash earned.
        CompanyReport report = ReportWithSecondYear(("DepreciationAndAmortization", 10m));
        report.AddAnnualBalanceSheet(Fy2020, CreateRawReport(("LongTermDebt", 500m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("LongTermDebt", 100m)));

        _ = Process(report).AverageNetCashFlow.Should().Be(60m);
    }

    [Theory]
    [InlineData("ChangesInCash")]
    [InlineData("OperatingCashFlow")] // CJ, BNE: no cash held, so the provider leaves the zero change out
    [InlineData("NetIncomeFromContinuingOperations")]
    public void NetCashFlow_StatementWithACashChangeOrOperatingFigures_Counts(string key) {
        CompanyReport report = Process(ReportWithSecondYear((key, 0m)));

        _ = report.AverageNetCashFlow.Should().Be(30m);
        _ = report.AverageDividendsPaid.Should().Be(4m);
    }

    [Fact]
    public void NetCashFlow_CashChangeFromOpeningAndClosingCash_Counts() {
        _ = Process(ReportWithSecondYear(("BeginningCashPosition", 10m), ("EndCashPosition", 30m))).AverageNetCashFlow.Should().Be(40m);
    }

    [Fact]
    public void NetCashFlow_NearlyEmptyStatement_IsNotARoeYear() {
        CompanyReport report = ReportWithSecondYear(("CapitalExpenditureReported", 30m));
        report.AddAnnualCashFlowStatement(Fy2022, CreateRawReport(("OperatingCashFlow", 100m), ("ChangesInCash", 40m)));
        foreach (DateOnly date in new[] { Fy2020, Fy2021, Fy2022 })
            report.AddAnnualBalanceSheet(date, CreateRawReport(("StockholdersEquity", 1000m)));

        _ = Process(report);

        _ = report.RoeCashFlowNumerator.Should().Be(60m + 8m + 40m);
        _ = report.RoeCashFlowEquity.Should().Be(2000m, "2021 does not count");
    }

    [Fact]
    public void NetCashFlow_OnlyNearlyEmptyStatements_AveragesAreNull() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("CapitalExpenditureReported", 30m)));

        _ = Process(report);

        _ = report.AverageNetCashFlow.Should().BeNull();
        _ = report.AverageDividendsPaid.Should().BeNull();
    }

    // V11: the provider sometimes files capex as investment purchases, in three equal keys. A year with D&A but no capex
    // was then left out of owner earnings (CVE 2023-25, SU 2025).

    /// <summary>A year with operating cash flow 300, D&amp;A 100 and these fields.</summary>
    private static RawReportDataMap YearWithDA(params (string Key, decimal Value)[] fields) {
        RawReportDataMap year = CreateRawReport(fields);
        year["OperatingCashFlow"] = 300m;
        year["DepreciationAndAmortization"] = 100m;
        return year;
    }

    private static RawReportDataMap YearWithInvestments(decimal amount, params (string Key, decimal Value)[] fields) {
        RawReportDataMap year = YearWithDA(fields);
        year["NetInvestmentPropertiesPurchaseAndSale"] = amount;
        year["NetInvestmentPurchaseAndSale"] = amount;
        year["PurchaseOfInvestment"] = amount;
        return year;
    }

    private static decimal? AverageOwnerEarningsOf(params RawReportDataMap[] years) {
        var report = NewReport();
        for (int i = 0; i < years.Length; i++)
            report.AddAnnualCashFlowStatement(Fy2020.AddYears(i), years[i]);
        return Process(report).AverageOwnerEarnings;
    }

    [Theory]
    [InlineData(-50)]
    [InlineData(-90)]
    [InlineData(-200)]
    public void OwnerEarnings_CapExFiledAsInvestments_IsCapEx(int amount) {
        _ = AverageOwnerEarningsOf(YearWithInvestments(amount)).Should().Be(300m + amount);
    }

    [Theory]
    [InlineData(-49)]  // SU 2020: 113M beside 9.5B of D&A is not its capex
    [InlineData(-201)] // A REIT's purchases are not maintenance
    [InlineData(90)]
    public void OwnerEarnings_InvestmentsNotLikeCapEx_YearIsLeftOut(int amount) {
        _ = AverageOwnerEarningsOf(YearWithInvestments(amount)).Should().BeNull();
    }

    [Theory]
    [InlineData("NetInvestmentPurchaseAndSale")]
    [InlineData("PurchaseOfInvestment")]
    public void OwnerEarnings_InvestmentKeysDiffer_YearIsLeftOut(string key) {
        // IFC: securities bought and sold
        RawReportDataMap year = YearWithInvestments(-90m);
        year[key] = -95m;
        _ = AverageOwnerEarningsOf(year).Should().BeNull();
    }

    [Fact]
    public void OwnerEarnings_CapExFiledAsInvestments_WithAnUntrustedNetSale() {
        // SU 2025: NetPPEPurchaseAndSale has only the sales (66M)
        _ = AverageOwnerEarningsOf(YearWithInvestments(-90m, ("NetPPEPurchaseAndSale", 6m), ("SaleOfPPE", 6m))).Should().Be(210m);
    }

    [Fact]
    public void OwnerEarnings_CapExFiledAsInvestments_OneOffSaleIsStillLimited() {
        // V7 applies afterwards
        _ = AverageOwnerEarningsOf(
            YearWithDA(("PurchaseOfPPE", -90m)),
            YearWithDA(("PurchaseOfPPE", -90m)),
            YearWithInvestments(-90m, ("SaleOfPPE", 600m))).Should().Be(210m);
    }

    [Fact]
    public void OwnerEarnings_CapExFiledAsInvestments_AlsoInAYearWithANearlyEmptyCapExKey() {
        // CVE 2022: PurchaseOfPPE -50M, and 3,708M as investments; capex filed there in 2023-25 too
        _ = AverageOwnerEarningsOf(YearWithInvestments(-90m, ("PurchaseOfPPE", -10m)), YearWithInvestments(-90m))
            .Should().Be(205m, "(300 - 100 + 300 - 90) / 2");
    }

    [Fact]
    public void OwnerEarnings_NearlyEmptyCapExKey_CompanyNeverFilesCapExAsInvestments_InvestmentsAreNotCapEx() {
        // BBUC: every year has a capex key
        _ = AverageOwnerEarningsOf(YearWithInvestments(-90m, ("PurchaseOfPPE", -10m)), YearWithDA(("PurchaseOfPPE", -90m)))
            .Should().Be(250m, "(300 - 10 + 300 - 90) / 2");
    }

    [Theory]
    [InlineData(-24, 198)]   // (300 - 24 - 90 + 300 - 90) / 2
    [InlineData(-25, 242.5)] // (300 - 25 + 300 - 90) / 2
    [InlineData(-88, 211)]   // SU 2024 has its capex in both places; it must not count twice
    public void OwnerEarnings_CapExKeyOfAQuarterOfDA_InvestmentsAreNotAddedToIt(int purchases, double expected) {
        _ = AverageOwnerEarningsOf(YearWithInvestments(-90m, ("PurchaseOfPPE", purchases)), YearWithInvestments(-90m))
            .Should().Be((decimal)expected);
    }

    [Fact]
    public void OwnerEarnings_InvestmentsWithoutDA_AreNotCapEx() {
        RawReportDataMap year = YearWithInvestments(-90m);
        year["DepreciationAndAmortization"] = 0m;
        _ = AverageOwnerEarningsOf(year).Should().Be(300m);
    }

    [Fact]
    public void OwnerEarnings_CapEx_FallsBackToCapitalExpenditure() {
        // CDE 2022, QSR 2022: negative, unlike CapitalExpenditureReported
        _ = AverageOwnerEarningsOf(YearWithDA(("CapitalExpenditure", -40m))).Should().Be(260m);
    }

    [Fact]
    public void OwnerEarnings_CapEx_CapitalExpenditureIsTheLastFallback() {
        _ = AverageOwnerEarningsOf(YearWithDA(("CapitalExpenditure", -40m), ("CapitalExpenditureReported", 30m))).Should().Be(270m);
    }

    [Fact]
    public void OwnerEarnings_CapEx_PositiveCapitalExpenditure_IsNotTrusted() {
        _ = AverageOwnerEarningsOf(YearWithDA(("CapitalExpenditure", 40m))).Should().BeNull();
    }

    // V6: the latest year's net cash flow, shown next to its average. Same latest year as V2's, but it needs no capex.

    private static CompanyReport TwoYearNetCashFlowReport(params (string Key, decimal Value)[] latestYear) {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("OperatingCashFlow", 100m), ("ChangesInCash", 50m)));
        report.AddAnnualCashFlowStatement(Fy2022, CreateRawReport(latestYear));
        return report;
    }

    [Fact]
    public void LatestNetCashFlow_IsTheNewestAnnualStatement() {
        CompanyReport report = Process(TwoYearNetCashFlowReport(
            ("OperatingCashFlow", 100m), ("ChangesInCash", 20m), ("NetIssuancePaymentsOfDebt", 5m), ("Depreciation", 10m)));

        _ = report.LatestNetCashFlow.Should().Be(15m);
        _ = report.AverageNetCashFlow.Should().Be(32.5m);
        _ = report.LatestOwnerEarnings.Should().BeNull("no capex");
    }

    [Fact]
    public void LatestNetCashFlow_NearlyEmptyStatement_IsNull() {
        _ = Process(TwoYearNetCashFlowReport(("NetPPEPurchaseAndSale", -30m))).LatestNetCashFlow.Should().BeNull();
    }

    [Fact]
    public void LatestNetCashFlow_OldStatement_IsNull() {
        CompanyReport report = TwoYearNetCashFlowReport(("OperatingCashFlow", 100m), ("ChangesInCash", 20m));
        AddNewerReport(report, "non-annual balance sheet", Fy2022.AddDays(461));
        _ = Process(report).LatestNetCashFlow.Should().BeNull();
    }

    [Fact]
    public void LatestNetCashFlow_NoStatements_IsNull() {
        _ = Process(NewReport()).LatestNetCashFlow.Should().BeNull();
    }

    // V7: PP&E sales reduce capex only up to the company's median year, so a one-off asset sale is not earnings
    // (POU 2025: 3,796M of sales), while regular equipment sales (PHX) still count.

    [Fact]
    public void OwnerEarnings_CapEx_NetSaleOfPPEWithoutPurchases_IsNotEarnings() {
        _ = OwnerEarningsOf(("NetPPEPurchaseAndSale", 15m)).Should().Be(100m);
    }

    /// <summary>Average owner earnings of years with operating cash flow 200, purchases of 100 and these PP&amp;E sales.</summary>
    private static decimal? OwnerEarningsWithSales(params decimal[] sales) {
        var report = NewReport();
        for (int i = 0; i < sales.Length; i++) {
            report.AddAnnualCashFlowStatement(Fy2020.AddYears(i), CreateRawReport(
                ("OperatingCashFlow", 200m),
                ("PurchaseOfPPE", -100m),
                ("SaleOfPPE", sales[i]),
                ("NetPPEPurchaseAndSale", sales[i] - 100m)));
        }
        return Process(report).AverageOwnerEarnings;
    }

    [Fact]
    public void OwnerEarnings_CapEx_OneOffSaleOfPPE_IsNotEarnings() {
        _ = OwnerEarningsWithSales(0m, 0m, 600m).Should().Be(100m, "the median year has no sales");
    }

    [Fact]
    public void OwnerEarnings_CapEx_RegularSalesOfPPE_StillCount() {
        _ = OwnerEarningsWithSales(30m, 30m, 30m).Should().Be(130m);
    }

    [Fact]
    public void OwnerEarnings_CapEx_LargeSale_CountsUpToTheMedianYear() {
        _ = OwnerEarningsWithSales(30m, 15m, 600m).Should().Be(125m, "sales count as 30, 15 and 30");
    }

    [Fact]
    public void OwnerEarnings_CapEx_EvenNumberOfYears_MedianIsTheMiddlePairsAverage() {
        _ = OwnerEarningsWithSales(0m, 10m, 20m, 600m).Should().Be(110m, "median 15: sales count as 0, 10, 15 and 15");
    }

    [Fact]
    public void OwnerEarnings_CapEx_NegativeSale_IsStillAPurchase() {
        // The shape of WCP 2023 (whose figures don't tie to its change in cash). V7 leaves this as it was.
        _ = OwnerEarningsOf(
            ("OperatingCashFlow", 1742m),
            ("PurchaseOfPPE", -171m),
            ("SaleOfPPE", -765m),
            ("NetPPEPurchaseAndSale", -765m))
            .Should().Be(806m, "capex is the larger outflow, 171 + 765");
    }

    [Fact]
    public void OwnerEarnings_CapEx_FallsBackToPurchasePlusSale() {
        _ = OwnerEarningsOf(
            ("PurchaseOfPPE", -40m),
            ("SaleOfPPE", 10m),
            ("CapitalExpenditureReported", 99m))
            .Should().Be(70m);
    }

    [Fact]
    public void OwnerEarnings_CapEx_FallsBackToPurchaseAlone() {
        _ = OwnerEarningsOf(
            ("PurchaseOfPPE", -40m),
            ("CapitalExpenditureReported", 99m))
            .Should().Be(60m);
    }

    [Fact]
    public void OwnerEarnings_CapEx_FallsBackToCapitalExpenditureReported() {
        _ = OwnerEarningsOf(("CapitalExpenditureReported", 25m)).Should().Be(75m);
    }

    [Fact]
    public void OwnerEarnings_CapEx_DepreciationIsNotPartOfCapEx() {
        // The old formula was CapEx = NetPPE + Depreciation, which cancelled the depreciation add-back.
        _ = OwnerEarningsOf(
            ("Depreciation", 20m),
            ("NetPPEPurchaseAndSale", -30m))
            .Should().Be(90m);
    }

    // B10: prefer DepreciationAndAmortization, else Depreciation + Amortization,
    // else DepreciationAmortizationDepletion (without adding Depletion again).
    // Each case has capex 10, since a year with D&A but no capex key is left out of the average (B12).

    private static decimal? OwnerEarningsWithCapEx10(params (string Key, decimal Value)[] fields) =>
        OwnerEarningsOf([.. fields, ("NetPPEPurchaseAndSale", -10m)]);

    [Fact]
    public void OwnerEarnings_DepreciationAndAmortizationWithAmortization_CountsAmortizationOnce() {
        // The common B10 case: D&A and Amortization both present (often equal), no Depreciation key.
        _ = OwnerEarningsWithCapEx10(
            ("DepreciationAndAmortization", 50m),
            ("Amortization", 50m))
            .Should().Be(140m);
    }

    [Fact]
    public void OwnerEarnings_DepreciationAndAmortization_PreferredOverDepreciation() {
        _ = OwnerEarningsWithCapEx10(
            ("DepreciationAndAmortization", 50m),
            ("Depreciation", 30m),
            ("Amortization", 20m))
            .Should().Be(140m);
    }

    [Fact]
    public void OwnerEarnings_NoDepreciationAndAmortization_UsesDepreciationPlusAmortization() {
        _ = OwnerEarningsWithCapEx10(
            ("Depreciation", 30m),
            ("Amortization", 10m))
            .Should().Be(130m);
    }

    [Fact]
    public void OwnerEarnings_DepreciationAndAmortization_StillAddsDepletion() {
        _ = OwnerEarningsWithCapEx10(
            ("DepreciationAndAmortization", 50m),
            ("Depletion", 5m))
            .Should().Be(145m);
    }

    [Fact]
    public void OwnerEarnings_OnlyDepreciationAmortizationDepletion_UsesIt() {
        _ = OwnerEarningsWithCapEx10(("DepreciationAmortizationDepletion", 40m)).Should().Be(130m);
    }

    [Fact]
    public void OwnerEarnings_DepreciationAmortizationDepletionFallback_DoesNotAddDepletionAgain() {
        _ = OwnerEarningsWithCapEx10(
            ("DepreciationAmortizationDepletion", 40m),
            ("Depletion", 40m))
            .Should().Be(130m);
    }

    [Fact]
    public void OwnerEarnings_DepletionEqualToDepreciationAndAmortization_IsNotAddedTwice() {
        // B15 (decision 27): IPCO 2023 reports D&A and depletion as the same 111.3M, with a slightly larger DAD, so
        // the D&A figure is the depletion. 100 + 111.3 - 10, not 100 + 222.6 - 10.
        _ = OwnerEarningsWithCapEx10(
            ("DepreciationAndAmortization", 111.3m),
            ("Depletion", 111.3m),
            ("DepreciationAmortizationDepletion", 112.9m))
            .Should().Be(201.3m);
    }

    [Fact]
    public void OwnerEarnings_DepreciationAmortizationDepletion_IgnoredWhenDepreciationAndAmortizationPresent() {
        _ = OwnerEarningsWithCapEx10(
            ("DepreciationAndAmortization", 50m),
            ("DepreciationAmortizationDepletion", 70m))
            .Should().Be(140m);
    }

    #endregion

    #region B12 - missing or incomplete capex

    // Decision 14: when NetPPEPurchaseAndSale and PurchaseOfPPE are both present, use the larger outflow.

    [Fact]
    public void OwnerEarnings_CapEx_NetPPEMissesPurchases_UsesPurchasePlusSale() {
        // The SU 2024 shape: NetPPE +5 (just some proceeds) while purchases were -60.
        _ = OwnerEarningsOf(
            ("NetPPEPurchaseAndSale", 5m),
            ("PurchaseOfPPE", -60m),
            ("SaleOfPPE", 4m))
            .Should().Be(44m);
    }

    [Fact]
    public void OwnerEarnings_CapEx_NetPPESmallerOutflow_NoSaleKey_UsesPurchase() {
        _ = OwnerEarningsOf(
            ("NetPPEPurchaseAndSale", -30m),
            ("PurchaseOfPPE", -50m))
            .Should().Be(50m);
    }

    [Fact]
    public void OwnerEarnings_CapEx_NetPPELargerOutflow_KeepsNetPPE() {
        // NetPPE = PurchaseOfPPE, ignoring the sale proceeds: the larger outflow is kept.
        _ = OwnerEarningsOf(
            ("NetPPEPurchaseAndSale", -40m),
            ("PurchaseOfPPE", -40m),
            ("SaleOfPPE", 10m))
            .Should().Be(60m);
    }

    // Decision 15: a year with D&A > 0 but no capex key is left out of the owner-earnings average.

    [Fact]
    public void OwnerEarnings_YearWithDepreciationButNoCapEx_LeftOutOfOwnerEarningsAverageOnly() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("ChangesInCash", 10m),
            ("DepreciationAndAmortization", 20m),
            ("NetPPEPurchaseAndSale", -30m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("ChangesInCash", 30m),
            ("DepreciationAndAmortization", 50m)));

        _ = Process(report);

        _ = report.AverageOwnerEarnings.Should().Be(90m);
        _ = report.AverageNetCashFlow.Should().Be(20m);
        _ = report.NumAnnualProcessedCashFlowReports.Should().Be(2);
    }

    [Fact]
    public void OwnerEarnings_YearWithNeitherDepreciationNorCapEx_IsKept() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("NetPPEPurchaseAndSale", -30m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 80m)));

        _ = Process(report).AverageOwnerEarnings.Should().Be(75m);
    }

    [Fact]
    public void OwnerEarnings_YearWithDepletionButNoCapEx_IsLeftOut() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("NetPPEPurchaseAndSale", -30m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("Depletion", 10m)));

        _ = Process(report).AverageOwnerEarnings.Should().Be(70m);
    }

    [Fact]
    public void OwnerEarnings_NoYearHasCapEx_IsNull() {
        // W1: unknown, not 0 (decision 15's interim 0 is replaced).
        _ = OwnerEarningsOf(("DepreciationAndAmortization", 50m)).Should().BeNull();
    }

    // Decision 21: a non-negative NetPPEPurchaseAndSale with no PurchaseOfPPE (and D&A > 0) is not trusted as capex.
    // CapitalExpenditureReported is used when present; otherwise the year has no capex data.

    [Fact]
    public void OwnerEarnings_NonNegativeNetPPEWithoutPurchases_YearLeftOut() {
        // The SU 2025 shape: NetPPE +5 with no PurchaseOfPPE to check it against.
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2020, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("DepreciationAndAmortization", 20m),
            ("NetPPEPurchaseAndSale", -30m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("DepreciationAndAmortization", 50m),
            ("NetPPEPurchaseAndSale", 5m)));

        _ = Process(report).AverageOwnerEarnings.Should().Be(90m);
    }

    [Fact]
    public void OwnerEarnings_ZeroNetPPEWithoutPurchases_YearLeftOut() {
        _ = OwnerEarningsOf(
            ("DepreciationAndAmortization", 50m),
            ("NetPPEPurchaseAndSale", 0m))
            .Should().BeNull();
    }

    [Fact]
    public void OwnerEarnings_NonNegativeNetPPEWithoutPurchases_UsesCapitalExpenditureReported() {
        // 100 + 50 - 40
        _ = OwnerEarningsOf(
            ("DepreciationAndAmortization", 50m),
            ("NetPPEPurchaseAndSale", 5m),
            ("CapitalExpenditureReported", 40m))
            .Should().Be(110m);
    }

    [Fact]
    public void OwnerEarnings_NonNegativeNetPPEWithoutPurchases_NoDepreciation_YearKept() {
        // Nothing is added back, so a net sale of PP&E is taken at face value.
        _ = OwnerEarningsOf(("NetPPEPurchaseAndSale", 5m)).Should().Be(100m, "the year counts, the net sale does not (V7)");
    }

    // Decision 16: Depletion is not added again when DepreciationAmortizationDepletion equals D&A.

    [Fact]
    public void OwnerEarnings_DepletionAlreadyInsideDepreciationAndAmortization_NotAddedAgain() {
        _ = OwnerEarningsWithCapEx10(
            ("DepreciationAndAmortization", 50m),
            ("DepreciationAmortizationDepletion", 50m),
            ("Depletion", 5m))
            .Should().Be(140m);
    }

    [Fact]
    public void OwnerEarnings_DepletionSeparateFromDepreciationAndAmortization_IsAdded() {
        _ = OwnerEarningsWithCapEx10(
            ("DepreciationAndAmortization", 50m),
            ("DepreciationAmortizationDepletion", 55m),
            ("Depletion", 5m))
            .Should().Be(145m);
    }

    #endregion

    #region B6 - current dividends from the latest annual cash flow

    private static readonly DateOnly Q1Fy2022 = new(2022, 3, 31);
    private static readonly DateOnly Q2Fy2022 = new(2022, 6, 30);

    /// <summary>Adds a complete quarterly report set (cash flow, balance sheet, income statement) for the date.</summary>
    private static void AddQuarter(CompanyReport report, DateOnly date, params (string Key, decimal Value)[] cashFlowFields) {
        report.AddNonAnnualCashFlowStatement(date, CreateRawReport(cashFlowFields));
        report.AddNonAnnualBalanceSheet(date, CreateRawReport(("StockholdersEquity", 1000m)));
        report.AddNonAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", 10m)));
    }

    private static void AddAnnual(CompanyReport report, DateOnly date, params (string Key, decimal Value)[] cashFlowFields) {
        report.AddAnnualCashFlowStatement(date, CreateRawReport(cashFlowFields));
        report.AddAnnualBalanceSheet(date, CreateRawReport(("StockholdersEquity", 900m)));
        report.AddAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", 40m)));
    }

    [Fact]
    public void CurDividendsPaid_LatestReportIsAQuarter_UsesLatestAnnual() {
        var report = NewReport();
        AddAnnual(report, Fy2021, ("CashDividendsPaid", 20m));
        AddQuarter(report, Q1Fy2022, ("CashDividendsPaid", 5m));

        _ = Process(report).CurDividendsPaid.Should().Be(20m);
    }

    [Fact]
    public void CurDividendsPaid_GlitchedLatestQuarter_UsesLatestAnnual() {
        // The SU shape: June quarters hold a small negative value instead of a full quarter's dividends.
        var report = NewReport();
        AddAnnual(report, Fy2021, ("CashDividendsPaid", 2826m));
        AddQuarter(report, Q1Fy2022, ("CashDividendsPaid", 716m));
        AddQuarter(report, Q2Fy2022, ("CashDividendsPaid", -6m));

        _ = Process(report).CurDividendsPaid.Should().Be(2826m);
    }

    [Fact]
    public void CurDividendsPaid_UsesTheMostRecentAnnual() {
        var report = NewReport();
        AddAnnual(report, Fy2020, ("CashDividendsPaid", 10m));
        AddAnnual(report, Fy2021, ("CashDividendsPaid", 20m));

        _ = Process(report).CurDividendsPaid.Should().Be(20m);
    }

    [Fact]
    public void CurDividendsPaid_LatestAnnualWithoutDividends_IsZero() {
        var report = NewReport();
        AddAnnual(report, Fy2020, ("CashDividendsPaid", 10m));
        AddAnnual(report, Fy2021, ("ChangesInCash", 5m));
        AddQuarter(report, Q1Fy2022, ("CashDividendsPaid", 5m));

        _ = Process(report).CurDividendsPaid.Should().Be(0m);
    }

    [Fact]
    public void CurDividendsPaid_AnnualCashFlowWithoutMatchingBalanceSheet_StillUsed() {
        // The latest annual cash flow is used even when its balance sheet or income statement is missing.
        var report = NewReport();
        AddAnnual(report, Fy2020, ("CashDividendsPaid", 10m));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("CashDividendsPaid", 20m)));

        _ = Process(report).CurDividendsPaid.Should().Be(20m);
    }

    #endregion

    #region W1a - missing data is null

    [Fact]
    public void MissingBalanceSheetFields_AreNull() {
        var report = NewReport();
        AddAnnualWithBalanceSheet(report, Fy2021, CreateRawReport(("Goodwill", 30m)));

        _ = Process(report);

        _ = report.CurTotalShareholdersEquity.Should().BeNull();
        _ = report.CurRetainedEarnings.Should().BeNull();
        _ = report.OldestRetainedEarnings.Should().BeNull();
    }

    [Fact]
    public void MissingBalanceSheetFields_DerivedValuesAreNull() {
        // Book value needs equity; adjusted retained earnings need the current retained earnings.
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("CashDividendsPaid", 20m),
            ("NetCommonStockIssuance", -5m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("Goodwill", 30m)));
        report.AddAnnualIncomeStatement(Fy2021, CreateRawReport(("NetIncomeContinuousOperations", 100m)));

        _ = Process(report);

        _ = report.CurBookValue.Should().BeNull();
        _ = report.CurAdjustedRetainedEarnings.Should().BeNull();
    }

    [Fact]
    public void PresentBalanceSheetFields_DerivedValuesComputed() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("CashDividendsPaid", 20m),
            ("NetCommonStockIssuance", -5m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(
            ("StockholdersEquity", 500m), ("Goodwill", 30m), ("RetainedEarnings", 200m)));
        report.AddAnnualIncomeStatement(Fy2021, CreateRawReport(("NetIncomeContinuousOperations", 100m)));

        _ = Process(report);

        _ = report.CurBookValue.Should().Be(470m);
        // One year is both the oldest and the current: nothing falls after the oldest balance sheet, so nothing is
        // added back (decision 3). This was 225 (200 + 20 dividends + 5 bought back), counting that year twice.
        _ = report.CurAdjustedRetainedEarnings.Should().Be(200m);
    }

    [Fact]
    public void PresentBalanceSheetFields_AreRead() {
        var report = NewReport();
        AddAnnualWithBalanceSheet(report, Fy2021, CreateRawReport(
            ("StockholdersEquity", 500m), ("RetainedEarnings", 200m)));

        _ = Process(report);

        _ = report.CurTotalShareholdersEquity.Should().Be(500m);
        _ = report.CurRetainedEarnings.Should().Be(200m);
        _ = report.OldestRetainedEarnings.Should().Be(200m);
    }

    [Fact]
    public void NoAnnualCashFlow_AveragesAndDividendsAreNull() {
        // Was the decimal.MinValue sentinel, which overflowed when read back.
        var report = NewReport();
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("StockholdersEquity", 500m)));

        _ = Process(report);

        _ = report.AverageNetCashFlow.Should().BeNull();
        _ = report.AverageOwnerEarnings.Should().BeNull();
        _ = report.CurDividendsPaid.Should().BeNull();
        _ = report.NumAnnualProcessedCashFlowReports.Should().Be(0);
    }

    private static void AddAnnualWithBalanceSheet(CompanyReport report, DateOnly date, RawReportDataMap balanceSheet) {
        report.AddAnnualCashFlowStatement(date, CreateRawReport(("NetIncomeFromContinuingOperations", 100m)));
        report.AddAnnualBalanceSheet(date, balanceSheet);
        report.AddAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", 100m)));
    }

    #endregion

    #region Decision 23 - missing retained earnings are estimated with net income - dividends

    private static readonly DateOnly Fy2022 = new(2022, 12, 31);
    private static readonly DateOnly Fy2023 = new(2023, 12, 31);

    /// <summary>Adds a full annual report set; the balance sheet has RetainedEarnings only when <paramref name="re"/> is set.</summary>
    private static void AddYear(CompanyReport report, DateOnly date, decimal? re, decimal? netIncome, decimal dividends = 0m, decimal? shareIssuance = null,
        decimal? preferredIssuance = null) {
        var cashFlow = CreateRawReport(("CashDividendsPaid", dividends));
        if (shareIssuance is decimal issued)
            cashFlow["NetCommonStockIssuance"] = issued;
        if (preferredIssuance is decimal preferred)
            cashFlow["NetPreferredStockIssuance"] = preferred;
        var income = CreateRawReport(("TotalRevenue", 1000m));
        if (netIncome is decimal ni) {
            cashFlow["NetIncomeFromContinuingOperations"] = ni;
            income["NetIncomeContinuousOperations"] = ni;
        }
        var balanceSheet = CreateRawReport(("StockholdersEquity", 900m));
        if (re is decimal r)
            balanceSheet["RetainedEarnings"] = r;
        report.AddAnnualCashFlowStatement(date, cashFlow);
        report.AddAnnualIncomeStatement(date, income);
        report.AddAnnualBalanceSheet(date, balanceSheet);
    }

    [Fact]
    public void RetainedEarnings_Reported_UsedAsIs() {
        var report = NewReport();
        AddYear(report, Fy2021, re: 100m, netIncome: 50m);
        AddYear(report, Fy2022, re: 140m, netIncome: 50m, dividends: 10m);

        _ = Process(report);

        _ = report.CurRetainedEarnings.Should().Be(140m);
        _ = report.CurRetainedEarningsEstimated.Should().BeFalse();
        _ = report.OldestRetainedEarnings.Should().Be(100m);
        _ = report.OldestRetainedEarningsEstimated.Should().BeFalse();
    }

    [Fact]
    public void RetainedEarnings_MissingFromLatest_RolledForwardFromLastReported() {
        // The CVE shape: reported up to 2021, blank after. 100 + (50 - 10) + (30 - 5).
        var report = NewReport();
        AddYear(report, Fy2021, re: 100m, netIncome: 20m);
        AddYear(report, Fy2022, re: null, netIncome: 50m, dividends: 10m);
        AddYear(report, Fy2023, re: null, netIncome: 30m, dividends: 5m);

        _ = Process(report);

        _ = report.CurRetainedEarnings.Should().Be(165m);
        _ = report.CurRetainedEarningsEstimated.Should().BeTrue();
        _ = report.OldestRetainedEarnings.Should().Be(100m);
        _ = report.OldestRetainedEarningsEstimated.Should().BeFalse();
        // Adjusted figure = current + all dividends in the window (0 + 10 + 5).
        _ = report.CurAdjustedRetainedEarnings.Should().Be(180m);
    }

    // Review P8 and R61, decision 3: the add-backs count only years after the oldest balance sheet, up to the current
    // one. The oldest year's dividends and buybacks are already in OldestRetainedEarnings.
    [Fact]
    public void AdjustedRetainedEarnings_OldestYearsDividendsAreNotAddedBack() {
        var report = NewReport();
        AddYear(report, Fy2021, re: 100m, netIncome: 50m, dividends: 30m);
        AddYear(report, Fy2022, re: 140m, netIncome: 50m, dividends: 10m);

        _ = Process(report);

        // 140 + 10 (FY2022 only). Counting FY2021 too gave 170.
        _ = report.CurAdjustedRetainedEarnings.Should().Be(150m);
    }

    [Fact]
    public void AdjustedRetainedEarnings_OldestYearsShareIssuanceIsNotSubtracted() {
        var report = NewReport();
        AddYear(report, Fy2021, re: 100m, netIncome: 50m, shareIssuance: 400m);
        AddYear(report, Fy2022, re: 140m, netIncome: 50m, shareIssuance: -20m);

        _ = Process(report);

        // 140 + 20 bought back in FY2022. Subtracting FY2021's 400 issuance too gave -240.
        _ = report.CurAdjustedRetainedEarnings.Should().Be(160m);
    }

    [Fact]
    public void AdjustedRetainedEarnings_AStatementThatIsNotAFullYear_IsNotAddedBack() {
        // IMG: another company's statements (dividends, buybacks) filed between its own years; V12 leaves them out of
        // the averages, and they must not be in the add-backs either.
        var report = NewReport();
        AddYear(report, Fy2021, re: 100m, netIncome: 50m);
        report.AddAnnualCashFlowStatement(Fy2021.AddDays(120), CreateRawReport(
            ("NetIncomeFromContinuingOperations", 900m), ("CashDividendsPaid", 500m),
            ("NetCommonStockIssuance", -900m), ("NetPreferredStockIssuance", 30m)));
        AddYear(report, Fy2022, re: 140m, netIncome: 50m, dividends: 10m, shareIssuance: -20m, preferredIssuance: 5m);

        _ = Process(report);

        // 140 + 10 + 20 - 5 (FY2022 only); counting the other statement too gave 140 + 510 + 920 - 35 = 1535.
        _ = report.CurAdjustedRetainedEarnings.Should().Be(165m);
    }

    [Fact]
    public void RetainedEarnings_MissingFromOldest_RolledBackFromNextReported() {
        // The SU shape: blank in the early years. Oldest = 200 - 50 + 10.
        var report = NewReport();
        AddYear(report, Fy2021, re: null, netIncome: 20m, dividends: 5m);
        AddYear(report, Fy2022, re: 200m, netIncome: 50m, dividends: 10m);
        AddYear(report, Fy2023, re: 240m, netIncome: 50m, dividends: 10m);

        _ = Process(report);

        _ = report.OldestRetainedEarnings.Should().Be(160m);
        _ = report.OldestRetainedEarningsEstimated.Should().BeTrue();
        _ = report.CurRetainedEarnings.Should().Be(240m);
        _ = report.CurRetainedEarningsEstimated.Should().BeFalse();
    }

    [Fact]
    public void RetainedEarnings_YearWithoutNetIncomeInTheGap_NotEstimated() {
        var report = NewReport();
        AddYear(report, Fy2021, re: 100m, netIncome: 20m);
        AddYear(report, Fy2022, re: null, netIncome: null, dividends: 10m);
        AddYear(report, Fy2023, re: null, netIncome: 30m, dividends: 5m);

        _ = Process(report);

        _ = report.CurRetainedEarnings.Should().BeNull();
        _ = report.CurRetainedEarningsEstimated.Should().BeFalse();
        _ = report.CurAdjustedRetainedEarnings.Should().BeNull();
    }

    [Fact]
    public void RetainedEarnings_NeverReported_StaysNull() {
        var report = NewReport();
        AddYear(report, Fy2021, re: null, netIncome: 20m);
        AddYear(report, Fy2022, re: null, netIncome: 50m, dividends: 10m);

        _ = Process(report);

        _ = report.CurRetainedEarnings.Should().BeNull();
        _ = report.OldestRetainedEarnings.Should().BeNull();
        _ = report.CurRetainedEarningsEstimated.Should().BeFalse();
        _ = report.OldestRetainedEarningsEstimated.Should().BeFalse();
    }

    [Fact]
    public void RetainedEarnings_LatestQuarterBlank_UsesLatestAnnualAndFlagsIt() {
        // The latest report is a quarter without the figure; the latest annual has it. Quarterly net income isn't
        // used, so the figure stays at the year end, flagged because it isn't from the latest balance sheet.
        var report = NewReport();
        AddYear(report, Fy2021, re: 100m, netIncome: 20m);
        AddYear(report, Fy2022, re: 140m, netIncome: 50m, dividends: 10m);
        var q1 = new DateOnly(2023, 3, 31);
        report.AddNonAnnualCashFlowStatement(q1, CreateRawReport(("NetIncomeFromContinuingOperations", 15m)));
        report.AddNonAnnualIncomeStatement(q1, CreateRawReport(("NetIncomeContinuousOperations", 15m)));
        report.AddNonAnnualBalanceSheet(q1, CreateRawReport(("StockholdersEquity", 950m)));

        _ = Process(report);

        _ = report.CurRetainedEarnings.Should().Be(140m);
        _ = report.CurRetainedEarningsEstimated.Should().BeTrue();
    }

    #endregion

    #region B4 - working capital fallback

    /// <summary>
    /// Owner earnings (net income 100, no other add-backs or capex) of a FY2021 cash-flow statement without
    /// ChangeInWorkingCapital, so the change comes from the FY2020 and FY2021 annual balance sheets.
    /// </summary>
    private static decimal? OwnerEarningsWithBalanceSheets(RawReportDataMap prevBalanceSheet, RawReportDataMap curBalanceSheet) {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("NetIncomeFromContinuingOperations", 100m)));
        report.AddAnnualBalanceSheet(Fy2020, prevBalanceSheet);
        report.AddAnnualBalanceSheet(Fy2021, curBalanceSheet);
        return Process(report).AverageOwnerEarnings;
    }

    [Fact]
    public void OwnerEarnings_ReportedChangeInWorkingCapital_UsedAsIs() {
        var report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m),
            ("ChangeInWorkingCapital", -30m)));
        report.AddAnnualBalanceSheet(Fy2020, CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 50m)));
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("CurrentAssets", 200m), ("CurrentLiabilities", 50m)));

        _ = Process(report).AverageOwnerEarnings.Should().Be(70m);
    }

    [Fact]
    public void OwnerEarnings_WorkingCapitalIncrease_FromBalanceSheets_ReducesOwnerEarnings() {
        // Working capital 50 -> 80: an increase of 30 consumes cash, so it is -30 in the cash-flow convention.
        _ = OwnerEarningsWithBalanceSheets(
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 50m)),
            CreateRawReport(("CurrentAssets", 130m), ("CurrentLiabilities", 50m)))
            .Should().Be(70m);
    }

    [Fact]
    public void OwnerEarnings_WorkingCapitalDecrease_FromBalanceSheets_IncreasesOwnerEarnings() {
        _ = OwnerEarningsWithBalanceSheets(
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 50m)),
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 70m)))
            .Should().Be(120m);
    }

    [Fact]
    public void OwnerEarnings_WorkingCapitalFallback_ExcludesCash() {
        // Only cash grew (40 -> 100); non-cash working capital is 10 in both years.
        _ = OwnerEarningsWithBalanceSheets(
            CreateRawReport(("CurrentAssets", 100m), ("CashCashEquivalentsAndShortTermInvestments", 40m), ("CurrentLiabilities", 50m)),
            CreateRawReport(("CurrentAssets", 160m), ("CashCashEquivalentsAndShortTermInvestments", 100m), ("CurrentLiabilities", 50m)))
            .Should().Be(100m);
    }

    [Fact]
    public void OwnerEarnings_WorkingCapitalFallback_CashFallsBackToCashAndCashEquivalents() {
        _ = OwnerEarningsWithBalanceSheets(
            CreateRawReport(("CurrentAssets", 100m), ("CashAndCashEquivalents", 40m), ("CurrentLiabilities", 50m)),
            CreateRawReport(("CurrentAssets", 160m), ("CashAndCashEquivalents", 100m), ("CurrentLiabilities", 50m)))
            .Should().Be(100m);
    }

    [Fact]
    public void OwnerEarnings_WorkingCapitalFallback_PrefersCashIncludingShortTermInvestments() {
        // Using CashAndCashEquivalents (5 -> 5) would show a 60 increase in working capital.
        _ = OwnerEarningsWithBalanceSheets(
            CreateRawReport(("CurrentAssets", 100m), ("CashCashEquivalentsAndShortTermInvestments", 40m),
                ("CashAndCashEquivalents", 5m), ("CurrentLiabilities", 50m)),
            CreateRawReport(("CurrentAssets", 160m), ("CashCashEquivalentsAndShortTermInvestments", 100m),
                ("CashAndCashEquivalents", 5m), ("CurrentLiabilities", 50m)))
            .Should().Be(100m);
    }

    [Fact]
    public void OwnerEarnings_WorkingCapitalFallback_ExcludesCurrentDebt() {
        // Only current debt grew (10 -> 40); non-debt current liabilities are 40 in both years.
        _ = OwnerEarningsWithBalanceSheets(
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 50m), ("CurrentDebtAndCapitalLeaseObligation", 10m)),
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 80m), ("CurrentDebtAndCapitalLeaseObligation", 40m)))
            .Should().Be(100m);
    }

    [Fact]
    public void OwnerEarnings_WorkingCapitalFallback_CurrentDebtFallsBackToCurrentDebt() {
        _ = OwnerEarningsWithBalanceSheets(
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 50m), ("CurrentDebt", 10m)),
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 80m), ("CurrentDebt", 40m)))
            .Should().Be(100m);
    }

    [Fact]
    public void OwnerEarnings_WorkingCapitalFallback_PrefersCurrentDebtIncludingLeases() {
        _ = OwnerEarningsWithBalanceSheets(
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 50m),
                ("CurrentDebtAndCapitalLeaseObligation", 10m), ("CurrentDebt", 1m)),
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 80m),
                ("CurrentDebtAndCapitalLeaseObligation", 40m), ("CurrentDebt", 1m)))
            .Should().Be(100m);
    }

    [Fact]
    public void OwnerEarnings_WorkingCapitalFallback_MissingCurrentLiabilities_NoAdjustment() {
        _ = OwnerEarningsWithBalanceSheets(
            CreateRawReport(("CurrentAssets", 100m), ("CurrentLiabilities", 50m)),
            CreateRawReport(("CurrentAssets", 130m)))
            .Should().Be(100m);
    }

    #endregion

    // Review X1: the currency of the most recent balance sheet, for measuring the currency mismatch.
    [Fact]
    public void ReportingCurrency_IsTheMostRecentBalanceSheets() {
        var report = NewReport();
        AddYear(report, Fy2021, re: 100m, netIncome: 50m);
        report.AddAnnualBalanceSheet(new DateOnly(2022, 12, 31), new RawReportDataMap { Currency = "USD", ["StockholdersEquity"] = 900m, ["RetainedEarnings"] = 140m });
        report.AddAnnualCashFlowStatement(new DateOnly(2022, 12, 31), CreateRawReport(("NetIncomeFromContinuingOperations", 50m), ("CashDividendsPaid", 0m)));
        report.AddAnnualIncomeStatement(new DateOnly(2022, 12, 31), CreateRawReport(("NetIncomeContinuousOperations", 50m)));

        _ = Process(report);

        _ = report.ReportingCurrency.Should().Be("USD");
    }

    [Fact]
    public void ReportingCurrency_UnknownWhenNotStored() {
        var report = NewReport();
        AddYear(report, Fy2021, re: 100m, netIncome: 50m);

        _ = Process(report);

        _ = report.ReportingCurrency.Should().BeNull();
    }
}
