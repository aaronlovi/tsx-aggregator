using System;
using System.Collections.Generic;
using tsx_aggregator.models;
using Xunit;
using static tsx_aggregator.tests.TestDataFactory;

namespace tsx_aggregator.tests;

/// <summary>
/// The current equity of <see cref="CompanyReport"/> when TMX's interim balance sheet lumps minority interests into
/// <c>StockholdersEquity</c> (Scoring Fixes Plan V14): the annual sheets split them out (ELF 2025: 1,523M), the newest
/// quarter has no <c>MinorityInterest</c> key and equity equal to total equity. Measured on the 2026-11-29 copy: ACD,
/// AIM and ELF, no score change; SSRM's quarter is nearer the annual common equity and is left alone.
/// </summary>
public class CompanyReportMinorityInterestTests {
    private static readonly DateOnly Fy2025 = new(2025, 12, 31);
    private static readonly DateOnly Q3Fy2026 = new(2026, 9, 30);

    private static CompanyReport NewReport() => new("TST", "Test Co", "TSX", 1000);

    private static List<string> Process(CompanyReport report) {
        var warnings = new List<string>();
        report.ProcessReports(warnings);
        return warnings;
    }

    private static void AddAnnualSet(CompanyReport report, DateOnly date, params (string Key, decimal Value)[] balanceSheet) {
        report.AddAnnualBalanceSheet(date, CreateRawReport(balanceSheet));
        report.AddAnnualCashFlowStatement(date, CreateRawReport(("NetIncomeFromContinuingOperations", 10m)));
        report.AddAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", 10m)));
    }

    private static void AddQuarterSet(CompanyReport report, DateOnly date, params (string Key, decimal Value)[] balanceSheet) {
        report.AddNonAnnualBalanceSheet(date, CreateRawReport(balanceSheet));
        report.AddNonAnnualCashFlowStatement(date, CreateRawReport(("NetIncomeFromContinuingOperations", 10m)));
        report.AddNonAnnualIncomeStatement(date, CreateRawReport(("NetIncomeContinuousOperations", 10m)));
    }

    private static void AddSplitAnnual(CompanyReport report, decimal equity, decimal minorityInterest) =>
        AddAnnualSet(report, Fy2025,
            ("StockholdersEquity", equity),
            ("MinorityInterest", minorityInterest),
            ("TotalEquityGrossMinorityInterest", equity + minorityInterest));

    [Fact]
    public void ProcessReports_WhenTheQuarterLumpsMinorityInterest_TakesOutTheAnnualFigure() {
        CompanyReport report = NewReport();
        AddSplitAnnual(report, equity: 900m, minorityInterest: 150m);
        AddQuarterSet(report, Q3Fy2026, ("StockholdersEquity", 1100m), ("TotalEquityGrossMinorityInterest", 1100m));

        List<string> warnings = Process(report);

        Assert.Equal(950m, report.CurTotalShareholdersEquity);
        Assert.Contains($"Most recent figures: current StockholdersEquity less the MinorityInterest of the annual balance sheet of {Fy2025} (150)", warnings);
    }

    [Fact]
    public void ProcessReports_WhenTheQuarterHasAMinorityInterestKey_KeepsItsEquity() {
        CompanyReport report = NewReport();
        AddSplitAnnual(report, equity: 900m, minorityInterest: 150m);
        AddQuarterSet(report, Q3Fy2026, ("StockholdersEquity", 940m), ("MinorityInterest", 160m), ("TotalEquityGrossMinorityInterest", 1100m));

        _ = Process(report);

        Assert.Equal(940m, report.CurTotalShareholdersEquity);
    }

    [Fact]
    public void ProcessReports_WhenTheQuarterEquityDiffersFromTotalEquity_KeepsItsEquity() {
        CompanyReport report = NewReport();
        AddSplitAnnual(report, equity: 900m, minorityInterest: 150m);
        AddQuarterSet(report, Q3Fy2026, ("StockholdersEquity", 940m), ("TotalEquityGrossMinorityInterest", 1100m));

        _ = Process(report);

        Assert.Equal(940m, report.CurTotalShareholdersEquity);
    }

    [Fact]
    public void ProcessReports_WhenTheQuarterIsNearerTheAnnualCommonEquity_KeepsItsEquity() {
        // SSRM: 3,270M against an annual common 3,508M and total 4,314M; its quarter looks like common equity.
        CompanyReport report = NewReport();
        AddSplitAnnual(report, equity: 900m, minorityInterest: 300m);
        AddQuarterSet(report, Q3Fy2026, ("StockholdersEquity", 880m), ("TotalEquityGrossMinorityInterest", 880m));

        _ = Process(report);

        Assert.Equal(880m, report.CurTotalShareholdersEquity);
    }

    [Fact]
    public void ProcessReports_WhenTheAnnualMinorityInterestIsSmall_KeepsTheQuarterEquity() {
        CompanyReport report = NewReport();
        AddSplitAnnual(report, equity: 1000m, minorityInterest: 20m);
        AddQuarterSet(report, Q3Fy2026, ("StockholdersEquity", 1030m), ("TotalEquityGrossMinorityInterest", 1030m));

        _ = Process(report);

        Assert.Equal(1030m, report.CurTotalShareholdersEquity);
    }

    [Fact]
    public void ProcessReports_WhenTheNewestSheetIsAnnual_KeepsItsEquity() {
        CompanyReport report = NewReport();
        AddSplitAnnual(report, equity: 900m, minorityInterest: 150m);

        _ = Process(report);

        Assert.Equal(900m, report.CurTotalShareholdersEquity);
    }
}
