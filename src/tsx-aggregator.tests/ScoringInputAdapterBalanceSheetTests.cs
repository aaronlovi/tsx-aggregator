using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Input;
using tsx_aggregator.models;
using Xunit;
using static tsx_aggregator.tests.TestDataFactory;

namespace tsx_aggregator.tests;

/// <summary>
/// The shared core adapter's balance sheets (Shared Scoring LLD 4.3, 14.1, T4c): every kept annual sheet with retained
/// earnings estimated where missing (decision 23, W-1), the plausibility guard (XTRA's ×10⁶ sheet), and the current
/// sheet with tsx's fallbacks (X4).
/// </summary>
public class ScoringInputAdapterBalanceSheetTests {
    private static readonly DateOnly Fy2021 = new(2021, 12, 31);
    private static readonly DateOnly Fy2022 = new(2022, 12, 31);
    private static readonly DateOnly Fy2023 = new(2023, 12, 31);
    private static readonly DateOnly Fy2024 = new(2024, 12, 31);

    private static CompanyReport NewReport() => new("TST", "Test Co", "TSX", 1000);

    private static void Process(CompanyReport report) => report.ProcessReports(new List<string>());

    /// <summary>A full annual set: the sheet's keys as given, a cash flow with the given net income and dividends.</summary>
    private static void AddAnnualSet(CompanyReport report, DateOnly date, decimal netIncome, decimal dividends, params (string Key, decimal Value)[] sheet) {
        report.AddAnnualBalanceSheet(date, CreateRawReport(sheet));
        report.AddAnnualCashFlowStatement(date, CreateRawReport(
            ("NetIncomeFromContinuingOperations", netIncome), ("OperatingCashFlow", 100m), ("ChangesInCash", 1m), ("CashDividendsPaid", dividends)));
        report.AddAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", netIncome)));
    }

    private static List<DateOnly> Dates(IReadOnlyList<BalanceSheet> sheets) {
        List<DateOnly> dates = new();
        foreach (BalanceSheet sheet in sheets)
            dates.Add(sheet.ReportDate);
        return dates;
    }

    private static BalanceSheet SheetOf(IReadOnlyList<BalanceSheet> sheets, DateOnly date) {
        foreach (BalanceSheet sheet in sheets) {
            if (sheet.ReportDate == date)
                return sheet;
        }
        throw new InvalidOperationException($"no sheet {date}");
    }

    [Fact]
    public void AnnualBalanceSheets_WhenSheetsAreReported_MapsThemNewestFirst() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2023, 80m, -30m, ("StockholdersEquity", 900m), ("RetainedEarnings", 400m));
        AddAnnualSet(report, Fy2024, 80m, -30m, ("StockholdersEquity", 1000m), ("RetainedEarnings", 450m), ("Goodwill", 50m),
            ("OtherIntangibleAssets", 20m), ("LongTermDebtAndCapitalLeaseObligation", 300m), ("LongTermDebt", 250m),
            ("CurrentDebtAndCapitalLeaseObligation", 40m), ("CurrentDebt", 30m));
        Process(report);

        IReadOnlyList<BalanceSheet> sheets = ScoringInputAdapter.AnnualBalanceSheets(report);

        Assert.Equal(new[] { Fy2024, Fy2023 }, Dates(sheets));
        Assert.Equal(new BalanceSheet(Fy2024, Equity: 1000m, Goodwill: 50m, Intangibles: 20m, LongTermDebt: 300m, CurrentDebt: 40m,
            RetainedEarnings: 450m, RetainedEarningsEstimated: false, PreferredValue: null, Aoci: null), sheets[0]);
    }

    [Fact]
    public void AnnualBalanceSheets_WhenFiguresAreMissing_PassesZerosAndANullEquity() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2024, 80m, -30m, ("CurrentAssets", 10m));
        Process(report);

        BalanceSheet sheet = Assert.Single(ScoringInputAdapter.AnnualBalanceSheets(report));

        Assert.Null(sheet.Equity);
        Assert.Equal(0m, sheet.Goodwill);
        Assert.Equal(0m, sheet.Intangibles);
        Assert.Equal(0m, sheet.LongTermDebt);
        Assert.Equal(0m, sheet.CurrentDebt);
        Assert.Null(sheet.RetainedEarnings);
        Assert.False(sheet.RetainedEarningsEstimated);
    }

    [Theory]
    [InlineData(70, null, 50, 50)]   // goodwill reported; other intangibles = combined - goodwill
    [InlineData(70, 20, null, 50)]   // goodwill = combined - other intangibles
    [InlineData(70, null, null, 70)] // goodwill = all of the combined figure
    public void AnnualBalanceSheets_WhenGoodwillIsCombinedWithIntangibles_SplitsItAsTsxDoes(int combined, int? other, int? goodwill, int expectedGoodwill) {
        List<(string Key, decimal Value)> keys = new() { ("StockholdersEquity", 1000m), ("GoodwillAndOtherIntangibleAssets", combined) };
        if (other is int o)
            keys.Add(("OtherIntangibleAssets", o));
        if (goodwill is int g)
            keys.Add(("Goodwill", g));
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2024, 80m, -30m, keys.ToArray());
        Process(report);

        BalanceSheet sheet = Assert.Single(ScoringInputAdapter.AnnualBalanceSheets(report));

        Assert.Equal(expectedGoodwill, sheet.Goodwill);
        Assert.Equal(other ?? (goodwill is int gw ? combined - gw : 0), sheet.Intangibles);
    }

    [Fact]
    public void AnnualBalanceSheets_WhenRetainedEarningsAreMissing_EstimatesThemBackFromTheNextSheetThatHasThem() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2022, 60m, -10m, ("StockholdersEquity", 800m));
        AddAnnualSet(report, Fy2023, 80m, -30m, ("StockholdersEquity", 900m));
        AddAnnualSet(report, Fy2024, 90m, -40m, ("StockholdersEquity", 1000m), ("RetainedEarnings", 500m));
        Process(report);

        IReadOnlyList<BalanceSheet> sheets = ScoringInputAdapter.AnnualBalanceSheets(report);

        BalanceSheet fy2023 = SheetOf(sheets, Fy2023);
        Assert.Equal(450m, fy2023.RetainedEarnings); // 500 - (90 - 40)
        Assert.True(fy2023.RetainedEarningsEstimated);
        BalanceSheet fy2022 = SheetOf(sheets, Fy2022);
        Assert.Equal(400m, fy2022.RetainedEarnings); // 500 - (90 - 40) - (80 - 30)
        Assert.True(fy2022.RetainedEarningsEstimated);
        Assert.False(SheetOf(sheets, Fy2024).RetainedEarningsEstimated);
    }

    [Fact]
    public void AnnualBalanceSheets_WhenNoLaterSheetHasRetainedEarnings_LeavesThemMissing() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2023, 80m, -30m, ("StockholdersEquity", 900m), ("RetainedEarnings", 400m));
        AddAnnualSet(report, Fy2024, 90m, -40m, ("StockholdersEquity", 1000m));
        Process(report);

        BalanceSheet fy2024 = SheetOf(ScoringInputAdapter.AnnualBalanceSheets(report), Fy2024);

        Assert.Null(fy2024.RetainedEarnings);
        Assert.False(fy2024.RetainedEarningsEstimated);
    }

    [Fact]
    public void AnnualBalanceSheets_WhenAYearInBetweenHasNoNetIncome_LeavesTheEstimateMissing() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2023, 80m, -30m, ("StockholdersEquity", 900m));
        report.AddAnnualBalanceSheet(Fy2024, CreateRawReport(("StockholdersEquity", 1000m), ("RetainedEarnings", 500m)));
        report.AddAnnualCashFlowStatement(Fy2024, CreateRawReport(("OperatingCashFlow", 100m), ("ChangesInCash", 1m)));
        report.AddAnnualIncomeStatement(Fy2024, CreateRawReport(("TotalRevenue", 1m)));
        Process(report);

        BalanceSheet fy2023 = SheetOf(ScoringInputAdapter.AnnualBalanceSheets(report), Fy2023);

        Assert.Null(fy2023.RetainedEarnings);
        Assert.False(fy2023.RetainedEarningsEstimated);
    }

    [Fact]
    public void AnnualBalanceSheets_WhenASheetsEquityIsOver100TimesBothNeighbours_DropsItAsAUnitFault() {
        // XTRA's 2022-07-31 sheet, ×10⁶ (M-18).
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2021, 80m, 0m, ("StockholdersEquity", 1000m));
        AddAnnualSet(report, Fy2022, 80m, 0m, ("StockholdersEquity", 1_000_000_000m));
        AddAnnualSet(report, Fy2023, 80m, 0m, ("StockholdersEquity", 1100m));
        Process(report);

        Assert.Equal(new[] { Fy2023, Fy2021 }, Dates(ScoringInputAdapter.AnnualBalanceSheets(report)));
    }

    [Theory]
    [InlineData(100_000, 1000, 1000)]     // exactly 100 times: kept
    [InlineData(1_000_000, 1000, 20_000)] // under 100 times the larger neighbour
    [InlineData(1_000_000, -1000, -1000)] // absolute values: negative neighbours still make it a spike
    public void AnnualBalanceSheets_WhenASheetIsOrIsNotASpike_DropsOnlyASpike(int middle, int before, int after) {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2021, 80m, 0m, ("StockholdersEquity", before));
        AddAnnualSet(report, Fy2022, 80m, 0m, ("StockholdersEquity", middle));
        AddAnnualSet(report, Fy2023, 80m, 0m, ("StockholdersEquity", after));
        Process(report);

        int expected = middle > 100 * Math.Max(Math.Abs(before), Math.Abs(after)) ? 2 : 3;
        Assert.Equal(expected, ScoringInputAdapter.AnnualBalanceSheets(report).Count);
    }

    [Fact]
    public void AnnualBalanceSheets_WhenTwoAdjacentSheetsSpike_KeepsBoth() {
        // A known limit of "over 100 times both neighbours": each spike's neighbour is the other. None on the 2026-11-28 data.
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2021, 80m, 0m, ("StockholdersEquity", 1000m));
        AddAnnualSet(report, Fy2022, 80m, 0m, ("StockholdersEquity", 1_000_000_000m));
        AddAnnualSet(report, Fy2023, 80m, 0m, ("StockholdersEquity", 1_100_000_000m));
        AddAnnualSet(report, Fy2024, 80m, 0m, ("StockholdersEquity", 1100m));
        Process(report);

        Assert.Equal(4, ScoringInputAdapter.AnnualBalanceSheets(report).Count);
    }

    [Fact]
    public void AnnualBalanceSheets_WhenTheNewestSheetJumps_KeepsItAsALevelShift() {
        // A shell becoming a real company (GO.U, HMMC, EDCU): only a middle sheet can be a spike.
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2022, 80m, 0m, ("StockholdersEquity", 10m));
        AddAnnualSet(report, Fy2023, 80m, 0m, ("StockholdersEquity", 10m));
        AddAnnualSet(report, Fy2024, 80m, 0m, ("StockholdersEquity", 1_000_000m));
        Process(report);

        Assert.Equal(3, ScoringInputAdapter.AnnualBalanceSheets(report).Count);
    }

    [Fact]
    public void LatestBalanceSheet_WhenAQuarterFollowsTheLatestYear_IsTheQuarterWithDebtFromTheAnnualSheet() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2024, 80m, -30m, ("StockholdersEquity", 1000m), ("RetainedEarnings", 450m),
            ("LongTermDebt", 250m), ("CurrentDebt", 30m));
        DateOnly q2 = new(2025, 6, 30);
        report.AddNonAnnualBalanceSheet(q2, CreateRawReport(("StockholdersEquity", 1100m), ("RetainedEarnings", 480m), ("Goodwill", 5m)));
        report.AddNonAnnualCashFlowStatement(q2, CreateRawReport(("OperatingCashFlow", 20m)));
        report.AddNonAnnualIncomeStatement(q2, CreateRawReport(("NetIncomeContinuousOperations", 20m)));
        Process(report);

        BalanceSheet latest = ScoringInputAdapter.LatestBalanceSheet(report);

        Assert.Equal(new BalanceSheet(q2, Equity: 1100m, Goodwill: 5m, Intangibles: 0m, LongTermDebt: 250m, CurrentDebt: 30m,
            RetainedEarnings: 480m, RetainedEarningsEstimated: false, PreferredValue: null, Aoci: null), latest);
    }

    [Fact]
    public void LatestBalanceSheet_WhenALoneStatementIsNewerThanTheNewestCompleteSet_IsTheCompleteSet() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2024, 80m, -30m, ("StockholdersEquity", 1000m));
        report.AddNonAnnualCashFlowStatement(new DateOnly(2025, 3, 31), CreateRawReport(("OperatingCashFlow", 20m)));
        Process(report);

        Assert.Equal(Fy2024, ScoringInputAdapter.LatestBalanceSheet(report).ReportDate);
        Assert.Equal(new DateOnly(2025, 3, 31), ScoringInputAdapter.NewestReportDate(report));
    }

    [Fact]
    public void LatestBalanceSheet_WhenItsRetainedEarningsAreMissing_UsesTsxsForwardEstimate() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, Fy2023, 80m, -30m, ("StockholdersEquity", 900m), ("RetainedEarnings", 400m));
        AddAnnualSet(report, Fy2024, 90m, -40m, ("StockholdersEquity", 1000m));
        Process(report);

        BalanceSheet latest = ScoringInputAdapter.LatestBalanceSheet(report);

        Assert.Equal(Fy2024, latest.ReportDate);
        Assert.Equal(report.CurRetainedEarnings, latest.RetainedEarnings);
        Assert.NotNull(latest.RetainedEarnings);
        Assert.True(latest.RetainedEarningsEstimated);
    }

    [Fact]
    public void LatestBalanceSheet_WhenThereIsNoCompleteSet_HasNoFiguresAtTheNewestReportDate() {
        CompanyReport report = NewReport();
        report.AddAnnualCashFlowStatement(Fy2024, CreateRawReport(("OperatingCashFlow", 100m)));
        Process(report);

        BalanceSheet latest = ScoringInputAdapter.LatestBalanceSheet(report);

        Assert.Equal(new BalanceSheet(Fy2024, null, 0m, 0m, 0m, 0m, null, false, null, null), latest);
    }
}
