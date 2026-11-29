﻿using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Evaluation;
using tsx_aggregator.Services;
using CoreCheckResult = InnoAndLogic.Scoring.Rules.Evaluation.CheckResult;

namespace tsx_aggregator.models;

/// <summary>How far the shared core scored a company, as the REST API shows it (Shared Scoring LLD 8, T8a).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportScoringState>))]
public enum ReportScoringState {
    /// <summary>Scored by the core: the figures, checks and score are its verdict.</summary>
    Scored,

    /// <summary>The stored figures are missing or of a version this server can't read, until the requeue: no figures, every check n/a.</summary>
    Rebuilding,

    /// <summary>The core refused the market input (tsx-aggregator logs why): shown like <see cref="Rebuilding"/>.</summary>
    Failed,
}

/// <summary>What the company page shows about a listing besides its score.</summary>
/// <param name="Exchange">The exchange, TSX.</param>
/// <param name="CompanySymbol">The company's symbol.</param>
/// <param name="InstrumentSymbol">The listing's symbol (".U" trades in USD).</param>
/// <param name="CompanyName">The company's name.</param>
/// <param name="InstrumentName">The listing's name.</param>
/// <param name="PricePerShare">The quote in the listing currency; 0 = no quote.</param>
/// <param name="CurNumShares">The share count stored with the report.</param>
/// <param name="NumAnnualProcessedCashFlowReports">The company's current annual cash-flow reports.</param>
/// <param name="ReportingCurrency">The currency the company reports in (the override where TMX's tag is wrong); null = not known.</param>
/// <param name="MostRecentAnnualReportDate">The newest annual report's period end; null = none.</param>
/// <param name="MostRecentQuarterlyReportDate">The newest quarterly report's period end; null = none.</param>
/// <param name="LastUpdatedDate">When the raw reports last changed; null = not known.</param>
public sealed record CompanyListing(
    string Exchange,
    string CompanySymbol,
    string InstrumentSymbol,
    string CompanyName,
    string InstrumentName,
    decimal PricePerShare,
    long CurNumShares,
    int NumAnnualProcessedCashFlowReports,
    string? ReportingCurrency,
    DateTimeOffset? MostRecentAnnualReportDate,
    DateTimeOffset? MostRecentQuarterlyReportDate,
    DateTimeOffset? LastUpdatedDate);

/// <summary>
/// The company page (GET companies/{exchange}/{symbol}), the list and the alert, over the shared core's
/// <see cref="ScoreResult"/> (Shared Scoring LLD 14.1, T8a). Amounts are the core's display figures, in
/// <see cref="DisplayCurrency"/>; the checks and score are its verdict. The JSON names are the ones the app has bound to
/// since before the core. A company the core didn't score has no figures and every check n/a.
/// </summary>
public class CompanyFullDetailReport {
    /// <summary>The checks of either scorecard.</summary>
    public const int NumChecks = 16;

    private const decimal PercentPerFraction = 100m;
    private const int ConsistencyCheck = 16;

    private readonly ScoreResult? _score;
    private readonly CompanyFigures? _figures;
    private readonly RoeConsistencyWindow? _roeWindow;

    /// <param name="score">The core's score; set exactly when <paramref name="scoringState"/> is Scored.</param>
    /// <param name="scoring">Check 16's settings and the max price's target, shown with the score.</param>
    public CompanyFullDetailReport(CompanyListing listing, ReportScoringState scoringState, ScoreResult? score, ScoringOptions scoring) {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(scoring);
        if ((scoringState == ReportScoringState.Scored) != (score is not null))
            throw new ArgumentException($"A score goes with the Scored state only (state {scoringState}).", nameof(score));
        if (score is not null && score.Checks.Count != NumChecks)
            throw new ArgumentException($"A score has {NumChecks} checks, not {score.Checks.Count}.", nameof(score));

        _score = score;
        _figures = score?.DisplayFigures;
        Exchange = listing.Exchange;
        CompanySymbol = listing.CompanySymbol;
        InstrumentSymbol = listing.InstrumentSymbol;
        CompanyName = listing.CompanyName;
        InstrumentName = listing.InstrumentName;
        PricePerShare = listing.PricePerShare;
        CurNumShares = listing.CurNumShares;
        NumAnnualProcessedCashFlowReports = listing.NumAnnualProcessedCashFlowReports;
        ReportingCurrency = listing.ReportingCurrency;
        MostRecentAnnualReportDate = listing.MostRecentAnnualReportDate;
        MostRecentQuarterlyReportDate = listing.MostRecentQuarterlyReportDate;
        LastUpdatedDate = listing.LastUpdatedDate;
        ScoringState = scoringState;
        RoeConsistencyMinYears = scoring.RoeConsistencyMinYears;
        RoeConsistencyWindowYears = scoring.RoeConsistencyWindowYears;
        RoeConsistencyMinUsableYears = scoring.RoeConsistencyMinUsableYears;
        MaxPriceTargetReturnPct = scoring.MaxPriceTargetReturnPct;
        _roeWindow = score?.Scorecard == Scorecard.Ordinary && _figures is not null
            ? RoeConsistency.Window(_figures.RoeOwnerEarnings.Years.Count, scoring.ToEvaluationRules())
            : null;
        FinancialScorecard = score is not null && score.Scorecard != Scorecard.Ordinary ? new FinancialScorecard(score) : null;

        var checks = new CheckResult[NumChecks];
        for (int i = 0; i < NumChecks; i++)
            checks[i] = score is null ? CheckResult.NotAvailable : CheckResults.From(score.Checks[i].Outcome);
        AllChecks = checks;

        if (score is not null && score.Scorecard == Scorecard.Ordinary) {
            var thresholds = new string[NumChecks];
            for (int i = 0; i < NumChecks; i++)
                thresholds[i] = score.Checks[i].Threshold;
            OrdinaryCheckThresholds = thresholds;
        }
    }

    /// <summary>
    /// The report from a gRPC reply item: its listing fields, its scoring state and score, and the settings sent with it
    /// (0 from an older server: the defaults). An unspecified state (a server before the core) is rebuilding.
    /// </summary>
    public static CompanyFullDetailReport FromReplyItem(GetStocksDataReplyItem item) {
        ArgumentNullException.ThrowIfNull(item);
        var listing = new CompanyListing(
            Exchange: item.Exchange,
            CompanySymbol: item.CompanySymbol,
            InstrumentSymbol: item.InstrumentSymbol,
            CompanyName: item.CompanyName,
            InstrumentName: item.InstrumentName,
            PricePerShare: item.PerSharePrice is null ? 0M : item.PerSharePrice, // unset: no quote (decision 20)
            CurNumShares: item.CurrentNumShares,
            NumAnnualProcessedCashFlowReports: item.NumAnnualProcessedCashFlowReports,
            ReportingCurrency: item.ReportingCurrency.Length > 0 ? item.ReportingCurrency : null,
            MostRecentAnnualReportDate: item.MostRecentAnnualReportDate?.ToDateTimeOffset(),
            MostRecentQuarterlyReportDate: item.MostRecentQuarterlyReportDate?.ToDateTimeOffset(),
            LastUpdatedDate: item.LastUpdatedDate?.ToDateTimeOffset());
        var scoring = new ScoringOptions {
            RoeConsistencyMinYears = item.RoeConsistencyMinYears > 0 ? item.RoeConsistencyMinYears : ScoringOptions.DefaultRoeConsistencyMinYears,
            RoeConsistencyWindowYears = item.RoeConsistencyWindowYears > 0 ? item.RoeConsistencyWindowYears : ScoringOptions.DefaultRoeConsistencyWindowYears,
            RoeConsistencyMinUsableYears = item.RoeConsistencyMinUsableYears > 0 ? item.RoeConsistencyMinUsableYears : ScoringOptions.DefaultRoeConsistencyMinUsableYears,
            MaxPriceTargetReturnPct = item.MaxPriceTargetReturnPct is { } target && target > 0M ? target : ScoringOptions.DefaultMaxPriceTargetReturnPct,
        };
        if (item.ScoringState == Services.ScoringState.Scored && item.Score is not null)
            return new CompanyFullDetailReport(listing, ReportScoringState.Scored, ScoreResultMessages.ToScoreResult(item.Score), scoring);
        ReportScoringState state = item.ScoringState == Services.ScoringState.Failed ? ReportScoringState.Failed : ReportScoringState.Rebuilding;
        return new CompanyFullDetailReport(listing, state, score: null, scoring);
    }

    public string Exchange { get; }
    public string CompanySymbol { get; }
    public string InstrumentSymbol { get; }
    public string CompanyName { get; }
    public string InstrumentName { get; }
    public decimal PricePerShare { get; }

    /// <summary>Scored, Rebuilding or Failed.</summary>
    public ReportScoringState ScoringState { get; }

    // The core's display figures; null (0 for the debts) when not scored or the source data didn't have the figure (W1).
    public decimal CurLongTermDebt => _figures?.LongTermDebt ?? 0M;
    /// <summary>Debt due within a year (X3).</summary>
    public decimal CurShortTermDebt => _figures?.CurrentDebt ?? 0M;
    public decimal? CurTotalShareholdersEquity => _figures?.Equity;
    public decimal? CurBookValue => _figures?.BookValue;
    public long CurNumShares { get; }
    public decimal? AverageNetCashFlow => _figures?.AverageNetCashFlow;
    public decimal? AverageOwnerEarnings => _figures?.AverageOwnerEarnings;
    /// <summary>The latest year's owner earnings; null when there is no usable latest year (V2).</summary>
    public decimal? LatestOwnerEarnings => _figures?.LatestOwnerEarnings;
    /// <summary>The latest year's net cash flow, for display only (V6); null when there is no usable latest year.</summary>
    public decimal? LatestNetCashFlow => _figures?.LatestNetCashFlow;
    public decimal? CurDividendsPaid => _figures?.LatestDividendsPaid;
    /// <summary>Dividends averaged over the same years as <see cref="AverageNetCashFlow"/> (R94).</summary>
    public decimal? AverageDividendsPaid => _figures?.AverageDividends;
    public decimal? CurAdjustedRetainedEarnings => _figures?.AdjustedRetainedEarnings;
    public decimal? OldestRetainedEarnings => _figures?.OldestRetainedEarnings;
    public int NumAnnualProcessedCashFlowReports { get; }
    /// <summary>Check 16 passes with ROE (OE) of 10% or more in at least this many of the last <see cref="RoeConsistencyWindowYears"/>.</summary>
    public int RoeConsistencyMinYears { get; }
    public int RoeConsistencyWindowYears { get; }
    /// <summary>Fewer usable years than this makes check 16 n/a.</summary>
    public int RoeConsistencyMinUsableYears { get; }
    /// <summary>The est. return, in percent, that <see cref="MaxPrice"/> is set for (V3).</summary>
    public decimal MaxPriceTargetReturnPct { get; }
    public DateTimeOffset? MostRecentAnnualReportDate { get; }
    public DateTimeOffset? MostRecentQuarterlyReportDate { get; }
    public DateTimeOffset? LastUpdatedDate { get; }
    /// <summary>The balance sheet had no retained earnings, so the current figure was estimated (decision 23).</summary>
    public bool CurRetainedEarningsEstimated => _figures?.CurrentRetainedEarningsEstimated ?? false;
    /// <summary>As <see cref="CurRetainedEarningsEstimated"/>, for <see cref="OldestRetainedEarnings"/>.</summary>
    public bool OldestRetainedEarningsEstimated => _figures?.OldestRetainedEarningsEstimated ?? false;
    /// <summary>The currency the company reports in (X1); null when not known.</summary>
    public string? ReportingCurrency { get; }
    /// <summary>The month-end rate the figures were converted at into the price's currency; 1 when not converted.</summary>
    public decimal CurrencyRate => _score?.ReportingToPriceUsed?.Rate ?? 1M;
    /// <summary>The date of <see cref="CurrencyRate"/> (yyyy-MM-dd); null when not converted.</summary>
    public string? CurrencyRateDate => _score?.ReportingToPriceUsed is { } rate ? shared.Utilities.ToIsoDate(rate.RateDate) : null;
    /// <summary>Where <see cref="CurrencyRate"/> came from ("boc": the Bank of Canada); null when not converted.</summary>
    public string? CurrencyRateSource => _score?.ReportingToPriceUsed?.Source;
    /// <summary>True when a needed rate was missing: the price checks are n/a and the figures unconverted.</summary>
    public bool FxMissing => _score?.FxMissing ?? false;
    /// <summary>The currency of the figures: the price's, or the reporting currency without a rate; null when not scored.</summary>
    public string? DisplayCurrency => _score?.DisplayCurrency;
    /// <summary>
    /// V5: a bank's, lender's, insurer's or investment company's 16 checks, which are its score; null for other companies
    /// (whose ordinary checks below are then n/a).
    /// </summary>
    public FinancialScorecard? FinancialScorecard { get; }

    // Calculated by the core. Null when an input is missing, or a denominator is 0.

    /// <summary>
    /// Price × shares, the core's when scored; for a company it didn't score (rebuilding, failed), the quote × the stored share
    /// count, which needs no figures (T8b). Null without a quote or share count (decision 20).
    /// </summary>
    public decimal? CurMarketCap => _score is not null
        ? _score.MarketCap
        : PricePerShare > 0 && CurNumShares > 0 ? PricePerShare * CurNumShares : null;
    /// <summary>Long-term plus short-term debt: what checks 1 (D/E) and 10 (D/B) use (X3, decision 5).</summary>
    public decimal CurTotalDebt => _figures?.TotalDebt ?? 0M;
    public decimal? DebtToEquityRatio => _score?.DebtToEquity;
    public decimal? CurPriceToBookRatio => _score?.PriceToBook;
    /// <summary>Total debt over book value; the name is kept for the REST contract. Null on a financial scorecard.</summary>
    public decimal? LongTermDebtToBookRatio => _score?.DebtToBook;
    /// <summary>ROE from net cash flow plus dividends, as a fraction (B11).</summary>
    public decimal? ReturnOnEquity_FromCashFlow => _figures?.RoeCashFlow.Value / PercentPerFraction;
    /// <summary>ROE from owner earnings, as a fraction (B11).</summary>
    public decimal? ReturnOnEquity_FromOwnerEarnings => _figures?.RoeOwnerEarnings.Value / PercentPerFraction;
    public decimal? EstimatedNextYearBookValue_FromCashFlow => _figures?.BookValue + _figures?.AverageNetCashFlow;
    public decimal? EstimatedNextYearBookValue_FromOwnerEarnings => _figures?.BookValue + _figures?.AverageOwnerEarnings;
    /// <summary>Check 6's est. return in percent: net cash flow plus dividends over market cap (decision 2, R94).</summary>
    public decimal? EstimatedNextYearTotalReturnPercentage_FromCashFlow => _score?.EstimatedReturnCashFlow;
    /// <summary>Check 7's est. return in percent, on the lower of average and latest owner earnings (V2).</summary>
    public decimal? EstimatedNextYearTotalReturnPercentage_FromOwnerEarnings => _score?.EstimatedReturnOwnerEarnings;
    /// <summary>The highest price per share the scorecard accepts; null when it can't be computed or is ≤ 0 (W-9).</summary>
    public decimal? MaxPrice => _score?.MaxPrice;
    public decimal? PercentageUpside => _score?.PercentageUpside;

    // The ordinary scorecard's checks (W1); n/a for a financial company or one the core didn't score.

    public CheckResult DoesPassCheck_DebtToEquitySmallEnough => OrdinaryCheck(1);
    public CheckResult DoesPassCheck_BookValueBigEnough => OrdinaryCheck(2);
    public CheckResult DoesPassCheck_PriceToBookSmallEnough => OrdinaryCheck(3);
    public CheckResult DoesPassCheck_AvgCashFlow_Positive => OrdinaryCheck(4);
    public CheckResult DoesPassCheck_AvgOwnerEarningsPositive => OrdinaryCheck(5);
    public CheckResult DoesPassCheck_EstNextYearTotalReturn_CashFlow_BigEnough => OrdinaryCheck(6);
    public CheckResult DoesPassCheck_EstNextYeartotalReturn_OwnerEarnings_BigEnough => OrdinaryCheck(7);
    public CheckResult DoesPassCheck_EstNextYearTotalReturn_CashFlow_NotTooBig => OrdinaryCheck(8);
    public CheckResult DoesPassCheck_EstNextYeartotalReturn_OwnerEarnings_NotTooBig => OrdinaryCheck(9);
    public CheckResult DoesPassCheck_DebtToBookRatioSmallEnough => OrdinaryCheck(10);
    public CheckResult DoesPassCheck_RetainedEarningsPositive => OrdinaryCheck(11);
    public CheckResult DoesPassCheck_IsHistoryLongEnough => OrdinaryCheck(12);
    /// <summary>The 13th check (its name predates the DoesPassCheck_ convention).</summary>
    public CheckResult DidAdjustedRetainedEarningsIncrease => OrdinaryCheck(13);
    public CheckResult DoesPassCheck_ROE_FromCashFlow_BigEnough => OrdinaryCheck(14);
    public CheckResult DoesPassCheck_ROE_FromOwnerEarnings_BigEnough => OrdinaryCheck(15);

    /// <summary>
    /// How many usable years check 16 looks at: the last <see cref="RoeConsistencyWindowYears"/>, or all of them when there
    /// are fewer (the core's <see cref="RoeConsistency.Window"/>); null when there are fewer than
    /// <see cref="RoeConsistencyMinUsableYears"/> or not an ordinary score.
    /// </summary>
    public int? RoeOwnerEarningsYearsConsidered => _roeWindow is { Available: true } window ? window.ConsideredYears : null;
    /// <summary>How many of the years considered had ROE (OE) of 10% or more: check 16's figure.</summary>
    public int? RoeOwnerEarningsYearsAbove10 =>
        RoeOwnerEarningsYearsConsidered is not null && OrdinaryScore!.Checks[ConsistencyCheck - 1].Figure is decimal passing ? (int)passing : null;
    /// <summary>How many of the years considered must pass: N of the full window, or the same misses (M - N) over fewer, at least 1.</summary>
    public int? RoeOwnerEarningsYearsRequired => _roeWindow is { Available: true } window ? window.RequiredYears : null;
    /// <summary>Check 16: ROE (OE) of 10% or more in at least N of the last M years, scaled to fewer usable years (C16).</summary>
    public CheckResult DoesPassCheck_ROE_FromOwnerEarnings_Consistent => OrdinaryCheck(16);

    /// <summary>The ordinary checks' pass conditions, in check order, as the core states them; null on a financial scorecard or when not scored.</summary>
    public IReadOnlyList<string>? OrdinaryCheckThresholds { get; }

    /// <summary>The 16 checks of the company's scorecard, in order; all n/a when not scored. Not serialized: each has its own field.</summary>
    [JsonIgnore]
    public CheckResult[] AllChecks { get; }

    public bool DoesPassCheck_Overall => _score?.Score == NumChecks;
    /// <summary>Counts Pass only: NotAvailable earns nothing, like Fail, so the cutoff keeps its meaning.</summary>
    public int OverallScore => _score?.Score ?? 0;
    public int NotAvailableCount => _score?.NotAvailableChecks ?? NumChecks;

    /// <summary>The newest kept report is more than <see cref="ScoringOptions.StaleReportMonths"/> months old (V10, W-8), by the core.</summary>
    [JsonIgnore]
    public bool IsStale => _score?.IsStale ?? false;

    /// <summary>In the top list: scored, a high enough score, on reports that are not stale.</summary>
    [JsonIgnore]
    public bool IsTopScore => _score is not null && OverallScore >= ScoringOptions.TopScoreCutoff && !IsStale;

    private ScoreResult? OrdinaryScore => _score?.Scorecard == Scorecard.Ordinary ? _score : null;

    private CheckResult OrdinaryCheck(int number) =>
        OrdinaryScore is ScoreResult score ? CheckResults.From(score.Checks[number - 1].Outcome) : CheckResult.NotAvailable;
}
