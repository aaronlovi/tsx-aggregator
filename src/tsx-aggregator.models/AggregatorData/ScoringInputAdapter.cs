using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Input;

namespace tsx_aggregator.models;

/// <summary>
/// Builds the shared scoring core's input from a processed <see cref="CompanyReport"/> (Shared Scoring LLD 4, 14.1).
/// The years follow tsx's selection: V12b (an off-month set replaced soon after) and V12 (a statement less than 330
/// days after the last that counted) are not passed.
/// </summary>
public static class ScoringInputAdapter {
    /// <summary>
    /// Every annual year, newest first (T4a). A year counts for net cash flow when it has a cash change or operating
    /// figures (V9), and then a missing cash change is 0; it counts for owner earnings when it has operating cash flow
    /// or net income (V8). Dividends are passed as Abs (LLD 4.2). Capex per <see cref="ScoringCapex"/> (T4b).
    /// </summary>
    /// <exception cref="InvalidOperationException">The report wasn't processed.</exception>
    public static IReadOnlyList<AnnualYear> Years(CompanyReport report) {
        RequireProcessed(report);
        Dictionary<DateOnly, CapexInput> capex = ScoringCapex.ForYears(report.AnnualRawCashFlowReports, report.AnnualCashFlowItems);
        List<AnnualYear> years = new(report.AnnualCashFlowItems.Count);
        foreach ((DateOnly yearEnd, CashFlowItem item) in report.AnnualCashFlowItems)
            years.Add(ToAnnualYear(yearEnd, item, capex[yearEnd]));
        years.Reverse();
        return years;
    }

    /// <summary>The latest period end of any report kept after V12b (W-5, W-8); null when there is none.</summary>
    /// <exception cref="InvalidOperationException">The report wasn't processed.</exception>
    public static DateOnly? NewestReportDate(CompanyReport report) {
        RequireProcessed(report);
        return report.NewestKeptReportDate;
    }

    private static AnnualYear ToAnnualYear(DateOnly yearEnd, CashFlowItem item, CapexInput capex) {
        bool validForNetCashFlow = item.IsUsableForNetCashFlow;
        decimal? changeInCash = item.HasCashChange ? item.GrossCashFlow : validForNetCashFlow ? 0m : null;
        return new AnnualYear(
            YearEnd: yearEnd,
            ValidForNetCashFlow: validForNetCashFlow,
            ValidForOwnerEarnings: item.HasOperatingFigures,
            NetIncome: item.NetIncomeFromContinuingOperations,
            ReportedOperatingCashFlow: item.ReportedOperatingCashFlow,
            DepreciationAndAmortization: item.DepreciationAndAmortization,
            Depletion: item.Depletion,
            DeferredTax: item.DeferredTax,
            OtherNonCash: item.OtherNonCashItems,
            WorkingCapitalChange: item.ChangeInWorkingCapital,
            CapexPurchases: capex.Purchases,
            CapexIsNetOfSales: capex.IsNetOfSales,
            PpeSales: capex.PpeSales,
            ChangeInCash: changeInCash,
            NetDebtIssuance: item.NetIssuanceOfDebt,
            NetCommonIssuance: item.NetIssuanceOfStock,
            NetPreferredIssuance: item.NetIssuanceOfPreferredStock,
            DividendsPaid: Math.Abs(item.DividendsPaid));
    }

    private static void RequireProcessed(CompanyReport report) {
        ArgumentNullException.ThrowIfNull(report);
        if (!report.IsProcessed)
            throw new InvalidOperationException($"{report.Symbol}: ProcessReports must run before the scoring input is built");
    }
}
