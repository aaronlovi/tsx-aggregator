using System;
using System.Collections.Generic;
using tsx_aggregator.models;
using Xunit;
using static tsx_aggregator.tests.TestDataFactory;

namespace tsx_aggregator.tests;

/// <summary>
/// The long-term debt fallback (X4) when the debt has moved to current since the annual sheet (Scoring Fixes Plan V19):
/// TMX's interim sheet drops the long-term key and shows the debt as current, so the annual long-term figure is reduced
/// by the rise in current debt, not counted twice (POW ~4.8B, SFC ~1.05B). Measured on the 2026-11-29 copy: debt for 11
/// companies, no score change.
/// </summary>
public class CompanyReportDebtMovedToCurrentTests {
    private static readonly DateOnly Fy2025 = new(2025, 12, 31);
    private static readonly DateOnly Q3Fy2026 = new(2026, 9, 30);

    private static CompanyReport NewReport() => new("TST", "Test Co", "TSX", 1000);

    private static List<string> Process(CompanyReport report) {
        var warnings = new List<string>();
        report.ProcessReports(warnings);
        return warnings;
    }

    private static void AddAnnualSet(CompanyReport report, params (string Key, decimal Value)[] balanceSheet) {
        report.AddAnnualBalanceSheet(Fy2025, CreateRawReport([("StockholdersEquity", 1000m), .. balanceSheet]));
        report.AddAnnualCashFlowStatement(Fy2025, CreateRawReport(("NetIncomeFromContinuingOperations", 10m)));
        report.AddAnnualIncomeStatement(Fy2025, CreateRawReport(("NetIncomeContinuousOperations", 10m)));
    }

    private static void AddQuarterSet(CompanyReport report, params (string Key, decimal Value)[] balanceSheet) {
        report.AddNonAnnualBalanceSheet(Q3Fy2026, CreateRawReport([("StockholdersEquity", 1100m), .. balanceSheet]));
        report.AddNonAnnualCashFlowStatement(Q3Fy2026, CreateRawReport(("NetIncomeFromContinuingOperations", 10m)));
        report.AddNonAnnualIncomeStatement(Q3Fy2026, CreateRawReport(("NetIncomeContinuousOperations", 10m)));
    }

    [Fact]
    public void ProcessReports_WhenDebtMovedToCurrent_TakesTheRiseOffTheAnnualLongTermDebt() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, ("LongTermDebt", 300m), ("CurrentDebt", 20m));
        AddQuarterSet(report, ("CurrentDebt", 270m));

        List<string> warnings = Process(report);

        Assert.Equal(50m, report.CurLongTermDebt);
        Assert.Equal(270m, report.CurShortTermDebt);
        Assert.Contains($"Most recent figures: current LongTermDebt less 250 that moved to current debt since {Fy2025}", warnings);
    }

    [Fact]
    public void ProcessReports_WhenCurrentDebtRoseByMoreThanTheAnnualLongTermDebt_IsZero() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, ("LongTermDebt", 300m));
        AddQuarterSet(report, ("CurrentDebt", 400m));

        _ = Process(report);

        Assert.Equal(0m, report.CurLongTermDebt);
    }

    [Fact]
    public void ProcessReports_WhenCurrentDebtFell_KeepsTheAnnualLongTermDebt() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, ("LongTermDebt", 300m), ("CurrentDebt", 50m));
        AddQuarterSet(report, ("CurrentDebt", 10m));

        List<string> warnings = Process(report);

        Assert.Equal(300m, report.CurLongTermDebt);
        Assert.DoesNotContain(warnings, warning => warning.Contains("moved to current debt", StringComparison.Ordinal));
    }

    [Fact]
    public void ProcessReports_WhenTheQuarterHasNoCurrentDebtKey_KeepsTheAnnualLongTermDebt() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, ("LongTermDebt", 300m), ("CurrentDebt", 50m));
        AddQuarterSet(report);

        _ = Process(report);

        Assert.Equal(300m, report.CurLongTermDebt);
        Assert.Equal(50m, report.CurShortTermDebt);
    }

    [Fact]
    public void ProcessReports_WhenTheQuarterHasItsOwnLongTermDebt_KeepsIt() {
        CompanyReport report = NewReport();
        AddAnnualSet(report, ("LongTermDebt", 300m), ("CurrentDebt", 20m));
        AddQuarterSet(report, ("LongTermDebt", 120m), ("CurrentDebt", 200m));

        _ = Process(report);

        Assert.Equal(120m, report.CurLongTermDebt);
    }
}
