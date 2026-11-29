using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Input;
using InnoAndLogic.Scoring.Rules.Options;
using CoreAggregator = InnoAndLogic.Scoring.Rules.Aggregation.Aggregator;
using CoreFinancialGroup = InnoAndLogic.Scoring.Rules.Common.FinancialGroup;
using CoreFinancialYear = InnoAndLogic.Scoring.Rules.Input.FinancialYear;

namespace tsx_aggregator.models;

/// <summary>
/// Builds the shared scoring core's input from a processed <see cref="CompanyReport"/> (Shared Scoring LLD 4, 14.1).
/// The years follow tsx's selection: V12b (an off-month set replaced soon after) and V12 (a statement less than 330
/// days after the last that counted) are not passed.
/// </summary>
public static class ScoringInputAdapter {
    /// <summary>The year IFRS 17 reset insurers' equity: its change is not earnings (as tsx's financial scorecard).</summary>
    private const int Ifrs17ResetYear = 2022;

    /// <summary>
    /// The core's input (T4, T5a): years, annual and current balance sheets, the newest report date and, for a
    /// financial company, its group and financial years. The reporting currency is the newest complete set's tag, else
    /// <paramref name="listingCurrency"/> (raw reports stored before X1 have none, and tsx converted nothing for them).
    /// <paramref name="group"/> is tsx's group map (<see cref="FinancialGroups.Of"/>), null for the ordinary scorecard
    /// (brokers and asset managers stay ordinary, Q-26). A bank's or lender's AOCI change is left out of its economic
    /// earnings (Q-16 (a), as M-18 measured).
    /// </summary>
    /// <exception cref="InvalidOperationException">The report wasn't processed.</exception>
    public static CompanyInput Build(CompanyReport report, string listingCurrency, FinancialGroup? group) {
        RequireProcessed(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(listingCurrency);
        string currency = (string.IsNullOrWhiteSpace(report.ReportingCurrency) ? listingCurrency : report.ReportingCurrency).Trim().ToUpperInvariant();
        CoreFinancialGroup coreGroup = ToCoreGroup(group);
        IReadOnlyList<AnnualYear> years = Years(report);
        RawReportDataMap? newestAnnualSheet = NewestAnnualSheet(report);
        bool financial = coreGroup != CoreFinancialGroup.None;
        return new CompanyInput(
            CompanyKey: report.Symbol,
            ReportingCurrency: currency,
            Group: coreGroup,
            ExcludeAociFromEconomicEarnings: coreGroup is CoreFinancialGroup.Bank or CoreFinancialGroup.Lender,
            Years: years,
            AnnualBalanceSheets: AnnualBalanceSheets(report),
            LatestBalanceSheet: LatestBalanceSheet(report),
            NewestReportDate: NewestReportDate(report),
            FinancialYears: financial ? FinancialYears(report, years, coreGroup) : Array.Empty<CoreFinancialYear>(),
            LatestAnnualTotalAssets: financial ? newestAnnualSheet?["TotalAssets"] : null,
            LatestAnnualSeparateAccountAssets: financial ? newestAnnualSheet?["SeparateAccountAssets"] : null,
            TangibleEquityIntangibles: financial ? TangibleEquityIntangibles(report) : null);
    }

    /// <summary>
    /// The core's figures for an instrument (T6a): its group from TMX's sector and industry (<see cref="FinancialGroups.Of"/>),
    /// its listing currency as the fallback reporting currency, then the core's Aggregate with <paramref name="rules"/>.
    /// A failure (InvalidInput) is the core's, for the caller to log and count (LLD 4.6).
    /// </summary>
    /// <exception cref="InvalidOperationException">The report wasn't processed.</exception>
    public static Result<CompanyFigures> BuildFigures(CompanyReport report, string instrumentSymbol, string? sector, string? industry, AggregationRules rules) {
        CompanyInput input = Build(report, ProcessedReportFields.ListingCurrency(instrumentSymbol), FinancialGroups.Of(instrumentSymbol, sector, industry));
        return CoreAggregator.Aggregate(input, rules);
    }

    /// <summary>tsx's group (V5) as the core's; null is the ordinary scorecard.</summary>
    private static CoreFinancialGroup ToCoreGroup(FinancialGroup? group) => group switch {
        null => CoreFinancialGroup.None,
        FinancialGroup.Bank => CoreFinancialGroup.Bank,
        FinancialGroup.Lender => CoreFinancialGroup.Lender,
        FinancialGroup.Insurer => CoreFinancialGroup.Insurer,
        FinancialGroup.Investment => CoreFinancialGroup.Investment,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "unknown financial group"),
    };

    /// <summary>
    /// One financial year per annual year, newest first (T5a): net income to common reconciled as V5 does (null without
    /// an income statement or when it can't be reconciled), common dividends as Abs, sale gains under V5's guard, and
    /// an insurer's 2022 economic earnings marked unusable (IFRS 17 reset its equity). A year whose economic earnings a
    /// V5 guard set carries them as the W-14 override (T5b), for a bank or lender without the AOCI change, as M-18 measured.
    /// </summary>
    private static List<CoreFinancialYear> FinancialYears(CompanyReport report, IReadOnlyList<AnnualYear> years, CoreFinancialGroup group) {
        List<CoreFinancialYear> financialYears = new(years.Count);
        foreach (AnnualYear year in years) {
            RawReportDataMap cash = report.AnnualRawCashFlowReports[year.YearEnd];
            decimal? netIncome = report.AnnualRawIncomeStatements.TryGetValue(year.YearEnd, out RawReportDataMap? income)
                ? CompanyReport.ReconcileNetIncome(income, cash)
                : null;
            bool guarded = report.EconomicEarningsGuards.TryGetValue(year.YearEnd, out EconomicEarningsGuard? guard);
            decimal? economicOverride = guarded && group is CoreFinancialGroup.Bank or CoreFinancialGroup.Lender
                ? guard!.Economic - guard.AociChange
                : guard?.Economic;
            financialYears.Add(new CoreFinancialYear(
                YearEnd: year.YearEnd,
                NetIncomeToCommon: netIncome,
                CommonDividends: CompanyReport.CommonDividendsOf(cash),
                SaleGains: CompanyReport.SaleGainsOf(cash, netIncome),
                EconomicEarningsUsable: !(group == CoreFinancialGroup.Insurer && year.YearEnd.Year == Ifrs17ResetYear),
                HasEconomicEarningsOverride: guarded,
                EconomicEarningsOverride: economicOverride));
        }
        return financialYears;
    }

    /// <summary>
    /// FI-6's guard (T5b): intangibles over half of the current equity are the provider's mistake (GWO, FFH), so tangible
    /// equity counts none; null (the current sheet's intangibles) otherwise. The book value shown keeps them.
    /// </summary>
    private static decimal? TangibleEquityIntangibles(CompanyReport report) =>
        report.CurTotalShareholdersEquity is decimal equity && report.CurIntangibles > 0.5m * equity ? 0m : null;

    /// <summary>The newest annual balance sheet kept; null when there is none.</summary>
    private static RawReportDataMap? NewestAnnualSheet(CompanyReport report) {
        RawReportDataMap? newest = null;
        foreach (RawReportDataMap sheet in report.AnnualRawBalanceSheets.Values)
            newest = sheet;
        return newest;
    }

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
                PreferredValue: sheet["PreferredStock"],
                Aoci: sheet[CompanyReport.AociKey]));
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
