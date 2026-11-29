using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Data.Fx;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Evaluation;
using InnoAndLogic.Scoring.Rules.Input;
using InnoAndLogic.Scoring.Rules.Options;
using tsx_aggregator.models;
using tsx_aggregator.Services;
using MonthEnd = InnoAndLogic.Scoring.Rules.Common.MonthEnd;

namespace tsx_aggregator.tests;

/// <summary>
/// Test companies scored by the real shared core (Shared Scoring LLD 14.1, T8a): figures in, Evaluate at a price with a
/// fixed month-end USD → CAD rate of 1.25, and the report or reply item the API would build from the result.
/// </summary>
internal static class ScoredReports {
    public static readonly DateOnly ScoringDate = new(2026, 11, 29);

    public static readonly IFxRateSnapshot Rates =
        FxRateSnapshot.Create(MonthEnd.Target(ScoringDate), 7, [new FxRateRow(new DateOnly(2026, 10, 30), "USD", "CAD", 1.25m, FxSources.BankOfCanada)]);

    /// <summary>An ROE with the given per-year percents, newest first, each year on 1,000 of average equity.</summary>
    public static RoeResult Roe(decimal? pct, params decimal[] yearPcts) {
        var years = new List<RoeYear>();
        decimal sumNumerator = 0m;
        for (int i = 0; i < yearPcts.Length; i++) {
            years.Add(new RoeYear(new DateOnly(2025 - i, 12, 31), 10m * yearPcts[i], 1_000m, yearPcts[i]));
            sumNumerator += 10m * yearPcts[i];
        }
        return new RoeResult(pct, false, yearPcts.Length, sumNumerator, 1_000m * yearPcts.Length, years);
    }

    /// <summary>A company that passes all 16 ordinary checks at $10 a share and 100M shares (market cap 1B).</summary>
    public static CompanyFigures AllPass() => new() {
        ReportingCurrency = "CAD",
        NewestReportDate = new DateOnly(2026, 9, 30),
        HistoryYears = 5,
        NewestYearEnd = new DateOnly(2025, 12, 31),
        LatestBalanceSheetDate = new DateOnly(2026, 9, 30),
        Equity = 1_000_000_000m,
        BookValue = 1_000_000_000m,
        LongTermDebt = 100_000_000m,
        TotalDebt = 100_000_000m,
        LatestDividendsPaid = 0m,
        AverageNetCashFlow = 150_000_000m,
        AverageDividends = 0m,
        AverageOwnerEarnings = 150_000_000m,
        NetCashFlowYears = 5,
        OwnerEarningsYears = 5,
        RoeCashFlow = Roe(15m, 15m, 15m, 15m, 15m, 15m),
        RoeOwnerEarnings = Roe(15m, 15m, 15m, 15m, 15m, 15m),
        AdjustedRetainedEarnings = 500_000_000m,
        OldestRetainedEarnings = 100_000_000m,
    };

    /// <summary>A company that fails most checks: negative equity and cash flows.</summary>
    public static CompanyFigures LowScore() => AllPass() with {
        Equity = -100_000_000m, BookValue = -100_000_000m, AverageNetCashFlow = -50_000_000m, AverageOwnerEarnings = -50_000_000m,
        RoeCashFlow = RoeResult.Empty, RoeOwnerEarnings = RoeResult.Empty, AdjustedRetainedEarnings = -10_000_000m,
    };

    public static ScoreResult Evaluate(CompanyFigures figures, string instrumentSymbol = "ABC", decimal? price = 10m, long shares = 100_000_000,
        string? reportingCurrencyOverride = null, EvaluationRules? rules = null) {
        MarketInput market = ScoringMarket.Build(figures, instrumentSymbol, price, shares, reportingCurrencyOverride, ScoringDate, Rates.Get);
        InnoAndLogic.Scoring.Rules.Common.Result<ScoreResult> result = Evaluator.Evaluate(figures, market, rules ?? new EvaluationRules());
        return result.IsSuccess ? result.Value! : throw new InvalidOperationException($"{result.ErrorCode} {result.ErrorMessage}");
    }

    public static CompanyListing Listing(string instrumentSymbol = "ABC", string companyName = "Abc Corp", decimal price = 10m, long shares = 100_000_000,
        string? reportingCurrency = "CAD") => new(
        Exchange: "TSX", CompanySymbol: instrumentSymbol.Split('.')[0], InstrumentSymbol: instrumentSymbol, CompanyName: companyName,
        InstrumentName: companyName + " Common", PricePerShare: price, CurNumShares: shares, NumAnnualProcessedCashFlowReports: 5,
        ReportingCurrency: reportingCurrency, MostRecentAnnualReportDate: new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero),
        MostRecentQuarterlyReportDate: new DateTimeOffset(2026, 9, 30, 0, 0, 0, TimeSpan.Zero), LastUpdatedDate: null);

    /// <summary>The report for <paramref name="figures"/> scored at the listing's price.</summary>
    public static CompanyFullDetailReport Report(CompanyFigures figures, CompanyListing? listing = null, ScoringOptions? scoring = null,
        string? reportingCurrencyOverride = null) {
        CompanyListing shown = listing ?? Listing(reportingCurrency: reportingCurrencyOverride ?? figures.ReportingCurrency);
        ScoringOptions options = scoring ?? new ScoringOptions();
        ScoreResult score = Evaluate(figures, shown.InstrumentSymbol, shown.PricePerShare, shown.CurNumShares, reportingCurrencyOverride,
            options.ToEvaluationRules());
        return new CompanyFullDetailReport(shown, ReportScoringState.Scored, score, options);
    }

    /// <summary>A reply item as tsx-aggregator sends it, scored at <paramref name="price"/>.</summary>
    public static GetStocksDataReplyItem Item(CompanyFigures figures, string instrumentSymbol, string companyName, decimal price = 10m,
        long shares = 100_000_000) => new() {
        Exchange = "TSX",
        CompanySymbol = instrumentSymbol.Split('.')[0],
        InstrumentSymbol = instrumentSymbol,
        CompanyName = companyName,
        InstrumentName = companyName + " Common",
        PerSharePrice = price,
        CurrentNumShares = shares,
        NumAnnualProcessedCashFlowReports = 5,
        ReportingCurrency = figures.ReportingCurrency,
        RoeConsistencyMinYears = ScoringOptions.DefaultRoeConsistencyMinYears,
        RoeConsistencyWindowYears = ScoringOptions.DefaultRoeConsistencyWindowYears,
        RoeConsistencyMinUsableYears = ScoringOptions.DefaultRoeConsistencyMinUsableYears,
        MaxPriceTargetReturnPct = ScoringOptions.DefaultMaxPriceTargetReturnPct,
        ScoringState = ScoringState.Scored,
        Score = ScoreResultMessages.ToMessage(Evaluate(figures, instrumentSymbol, price, shares)),
    };
}
