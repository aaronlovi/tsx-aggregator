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

    /// <summary>
    /// Every annual balance sheet kept after V12b and the equity guard, newest first (T4c). Missing goodwill,
    /// intangibles and debt are 0 (decisions 6 and 7); debt prefers the figures with leases (X3). Missing retained
    /// earnings are estimated back from the next later sheet that has them, less each year's net income minus dividends
    /// in between (decision 23), because the core takes the oldest window year's (W-1); null without such a sheet, or
    /// when a year in between has no net income.
    /// </summary>
    /// <exception cref="InvalidOperationException">The report wasn't processed.</exception>
    public static IReadOnlyList<BalanceSheet> AnnualBalanceSheets(CompanyReport report) {
        RequireProcessed(report);
        List<BalanceSheet> sheets = new(report.AnnualRawBalanceSheets.Count);
        RetainedEarningsAnchor? anchor = null;
        List<DateOnly> newestFirst = new(report.AnnualRawBalanceSheets.Keys);
        newestFirst.Reverse();
        foreach (DateOnly date in newestFirst) {
            RawReportDataMap sheet = report.AnnualRawBalanceSheets[date];
            decimal? retainedEarnings = sheet["RetainedEarnings"];
            bool estimated = false;
            if (retainedEarnings is decimal reported) {
                anchor = new RetainedEarningsAnchor(date, reported);
            } else if (anchor is not null) {
                retainedEarnings = EstimateBack(report, anchor, date);
                estimated = retainedEarnings is not null;
            }
            sheets.Add(new BalanceSheet(
                ReportDate: date,
                Equity: sheet["StockholdersEquity"],
                Goodwill: CompanyReport.GoodwillOf(sheet) ?? 0m,
                Intangibles: CompanyReport.IntangiblesOf(sheet) ?? 0m,
                LongTermDebt: sheet.FirstPresent(CompanyReport.LongTermDebtKeys) ?? 0m,
                CurrentDebt: sheet.FirstPresent(CompanyReport.ShortTermDebtKeys) ?? 0m,
                RetainedEarnings: retainedEarnings,
                RetainedEarningsEstimated: estimated,
                PreferredValue: null,
                Aoci: null));
        }
        return sheets;
    }

    /// <summary>
    /// The current balance sheet (T4c): CompanyReport's current figures, from the newest complete report set with the
    /// annual debt fallback (X4) and tsx's forward retained-earnings estimate (decision 23). Without a complete set,
    /// no figures, dated at the newest report.
    /// </summary>
    /// <exception cref="InvalidOperationException">The report wasn't processed.</exception>
    public static BalanceSheet LatestBalanceSheet(CompanyReport report) {
        RequireProcessed(report);
        DateOnly date = report.MostRecentReportDate ?? report.NewestKeptReportDate ?? DateOnly.MinValue;
        return new BalanceSheet(
            ReportDate: date,
            Equity: report.CurTotalShareholdersEquity,
            Goodwill: report.CurGoodwill,
            Intangibles: report.CurIntangibles,
            LongTermDebt: report.CurLongTermDebt,
            CurrentDebt: report.CurShortTermDebt,
            RetainedEarnings: report.CurRetainedEarnings,
            RetainedEarningsEstimated: report.CurRetainedEarningsEstimated,
            PreferredValue: null,
            Aoci: null);
    }

    /// <summary>Retained earnings at <paramref name="sheetDate"/>: the anchor's less net income minus dividends of each year after the sheet, up to the anchor.</summary>
    private static decimal? EstimateBack(CompanyReport report, RetainedEarningsAnchor anchor, DateOnly sheetDate) {
        decimal? estimate = anchor.RetainedEarnings;
        foreach ((DateOnly yearEnd, CashFlowItem item) in report.AnnualCashFlowItems) {
            if (yearEnd > sheetDate && yearEnd <= anchor.Date)
                estimate -= item.NetIncomeFromContinuingOperations - item.DividendsPaid;
        }
        return estimate;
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
            DividendsPaid: item.DividendsPaid); // already Abs (CompanyReport)
    }

    private static void RequireProcessed(CompanyReport report) {
        ArgumentNullException.ThrowIfNull(report);
        if (!report.IsProcessed)
            throw new InvalidOperationException($"{report.Symbol}: ProcessReports must run before the scoring input is built");
    }
}

/// <summary>The nearest later annual sheet that reports retained earnings, the start of a backward estimate.</summary>
/// <param name="Date">The sheet's date.</param>
/// <param name="RetainedEarnings">Its reported retained earnings.</param>
internal sealed record RetainedEarningsAnchor(DateOnly Date, decimal RetainedEarnings);
