using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using InnoAndLogic.Scoring.Data.Fx;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Evaluation;
using InnoAndLogic.Scoring.Rules.Input;
using InnoAndLogic.Scoring.Rules.Options;
using tsx_aggregator.models;
using tsx_aggregator.shared;
using CoreErrorCodes = InnoAndLogic.Scoring.Rules.Common.ErrorCodes;
using ScoreResultOutcome = InnoAndLogic.Scoring.Rules.Common.Result<InnoAndLogic.Scoring.Rules.Evaluation.ScoreResult>;

namespace tsx_ops.Snapshots;

/// <summary>
/// An instrument the API would list, with the frozen price used for its snapshot row.
/// </summary>
internal sealed record SnapshotInstrument(
    long InstrumentId,
    string Exchange,
    string CompanySymbol,
    string CompanyName,
    string InstrumentSymbol,
    string InstrumentName,
    decimal PricePerShare,
    long NumShares,
    int NumAnnualCashFlowReports,
    string? Sector,
    string? Industry,
    string? ReportingCurrencyOverride = null);

/// <summary>The scoring settings, the month-end rates and the date one snapshot scores every company with.</summary>
/// <param name="Rules">The evaluation rules from tsx-ops' Scoring settings.</param>
/// <param name="Rates">The month-end rates, read in the command's transaction.</param>
/// <param name="ScoringDate">Today, the date the rates' month-end target and the stale flag are judged by.</param>
internal sealed record SnapshotScoring(EvaluationRules Rules, IFxRateSnapshot Rates, DateOnly ScoringDate);

/// <summary>Turns one company's figures, scored by the shared core, into one snapshot row.</summary>
internal static class SnapshotRowBuilder {
    public const string StatusOk = "ok";
    public const string StatusInvalid = "invalid";

    /// <summary>No figures stored with the report, or of a version this build can't read: scored after a requeue.</summary>
    public const string StatusRebuilding = "rebuilding";

    /// <summary>Followed by the core's error code when it refused the market input.</summary>
    public const string StatusFailedPrefix = "failed:";

    public const int NumChecks = 16;

    public static readonly IReadOnlyList<string> CheckColumns =
        Enumerable.Range(1, NumChecks).Select(i => $"c{i:00}").ToArray();

    public static readonly IReadOnlyList<string> Columns = [
        Snapshot.InstrumentIdColumn,
        Snapshot.SymbolColumn,
        "company_name",
        Snapshot.StatusColumn,
        "price_per_share",
        "num_shares",
        "cur_total_shareholders_equity",
        "cur_book_value",
        "cur_long_term_debt",
        "cur_short_term_debt",
        "average_net_cash_flow",
        "average_owner_earnings",
        "latest_owner_earnings",
        "cur_dividends_paid",
        "average_dividends_paid",
        "cur_adjusted_retained_earnings",
        "oldest_retained_earnings",
        "num_annual_cash_flow_reports",
        "debt_to_equity",
        "price_to_book",
        "debt_to_book",
        "roe_cf",
        "roe_oe",
        "roe_oe_years_above_10",
        "est_return_cf_pct",
        "est_return_oe_pct",
        "max_price",
        "reporting_currency",
        // T9: the scorecard, the currency of the amounts and the month-end rate they were converted at (empty: not converted)
        "scorecard", "display_currency", "fx_rate", "fx_rate_date", "fx_rate_source", "fx_missing",
        // Check 16 on either scorecard: its figure (the passing years) and the core's pass condition
        "c16_figure", "c16_threshold",
        "sector",
        "industry",
        // V5: the financial scorecard's group and figures; empty for other companies
        "fin_group", "fin_net_income", "fin_economic_earnings", "fin_lower_earnings", "fin_roe_ni", "fin_roe_econ", "fin_quality",
        "fin_book_multiple", "fin_payout", "fin_book_growth", "fin_equity_to_assets_pct", "fin_tangible_common_equity",
        .. CheckColumns,
        Snapshot.ScoreColumn,
        "na_count",
    ];

    /// <summary>
    /// Builds a row for an instrument whose processed report could not be read (the API would drop it).
    /// </summary>
    public static Dictionary<string, string> BuildUnreadable(SnapshotInstrument instrument, string status) {
        Dictionary<string, string> row = Columns.ToDictionary(c => c, _ => string.Empty, StringComparer.Ordinal);
        row[Snapshot.InstrumentIdColumn] = Format(instrument.InstrumentId);
        row[Snapshot.SymbolColumn] = instrument.InstrumentSymbol;
        row["company_name"] = instrument.CompanyName;
        row[Snapshot.StatusColumn] = status;
        row["price_per_share"] = Format(instrument.PricePerShare);
        row["sector"] = instrument.Sector ?? string.Empty;
        row["industry"] = instrument.Industry ?? string.Empty;
        return row;
    }

    // A missing figure is an empty cell; a check with missing inputs is N (W1).
    /// <summary>
    /// The row for one company, scored by the shared core's Evaluate at the frozen price with
    /// <paramref name="scoring"/>'s rates. Amounts are the core's display figures, in the listing currency when there is
    /// a rate; ratios are fractions (ROE, quality, payout, growth) as in earlier snapshots. A market input the core refuses
    /// gives a "failed:" row, an unknown figures version a "rebuilding" one.
    /// </summary>
    /// <param name="numShares">The share count stored with the report, as tsx-aggregator scores with it.</param>
    public static Dictionary<string, string> Build(SnapshotInstrument instrument, long numShares, CompanyFigures figures, SnapshotScoring scoring) {
        MarketInput market = ScoringMarket.Build(figures, instrument.InstrumentSymbol, instrument.PricePerShare, numShares,
            instrument.ReportingCurrencyOverride, scoring.ScoringDate, scoring.Rates.Get);
        ScoreResultOutcome result = Evaluator.Evaluate(figures, market, scoring.Rules);
        if (result.IsFailure) {
            return BuildUnreadable(instrument, result.ErrorCode == CoreErrorCodes.UnknownFiguresVersion
                ? StatusRebuilding : StatusFailedPrefix + result.ErrorCode);
        }

        ScoreResult score = result.Value!;
        CompanyFigures shown = score.DisplayFigures;
        var row = new Dictionary<string, string>(Columns.Count, StringComparer.Ordinal) {
            [Snapshot.InstrumentIdColumn] = Format(instrument.InstrumentId),
            [Snapshot.SymbolColumn] = instrument.InstrumentSymbol,
            ["company_name"] = instrument.CompanyName,
            [Snapshot.StatusColumn] = StatusOk,
            ["price_per_share"] = Format(instrument.PricePerShare),
            ["reporting_currency"] = instrument.ReportingCurrencyOverride ?? figures.ReportingCurrency,
            ["sector"] = instrument.Sector ?? string.Empty,
            ["industry"] = instrument.Industry ?? string.Empty,
            ["num_shares"] = Format(numShares),
            ["cur_total_shareholders_equity"] = Format(shown.Equity),
            ["cur_book_value"] = Format(shown.BookValue),
            ["cur_long_term_debt"] = Format(shown.LongTermDebt),
            ["cur_short_term_debt"] = Format(shown.CurrentDebt),
            ["average_net_cash_flow"] = Format(shown.AverageNetCashFlow),
            ["average_owner_earnings"] = Format(shown.AverageOwnerEarnings),
            ["latest_owner_earnings"] = Format(shown.LatestOwnerEarnings),
            ["cur_dividends_paid"] = Format(shown.LatestDividendsPaid),
            ["average_dividends_paid"] = Format(shown.AverageDividends),
            ["cur_adjusted_retained_earnings"] = Format(shown.AdjustedRetainedEarnings),
            ["oldest_retained_earnings"] = Format(shown.OldestRetainedEarnings),
            ["num_annual_cash_flow_reports"] = Format(instrument.NumAnnualCashFlowReports),
            ["debt_to_equity"] = Format(score.DebtToEquity),
            ["price_to_book"] = Format(score.PriceToBook),
            ["debt_to_book"] = Format(score.DebtToBook),
            ["roe_cf"] = Format(Fraction(shown.RoeCashFlow.Value)),
            ["roe_oe"] = Format(Fraction(shown.RoeOwnerEarnings.Value)),
            ["roe_oe_years_above_10"] = score.Scorecard == Scorecard.Ordinary ? Format(score.Checks[NumChecks - 1].Figure) : string.Empty,
            ["est_return_cf_pct"] = Format(score.EstimatedReturnCashFlow),
            ["est_return_oe_pct"] = Format(score.EstimatedReturnOwnerEarnings),
            ["max_price"] = Format(score.MaxPrice),
            ["scorecard"] = score.Scorecard.ToString(),
            ["display_currency"] = score.DisplayCurrency,
            ["fx_rate"] = Format(score.ReportingToPriceUsed?.Rate),
            ["fx_rate_date"] = score.ReportingToPriceUsed is { } rate ? Utilities.ToIsoDate(rate.RateDate) : string.Empty,
            ["fx_rate_source"] = score.ReportingToPriceUsed?.Source ?? string.Empty,
            ["fx_missing"] = score.FxMissing ? "true" : "false",
            ["c16_figure"] = Format(score.Checks[NumChecks - 1].Figure),
            ["c16_threshold"] = score.Checks[NumChecks - 1].Threshold,
            [Snapshot.ScoreColumn] = Format(score.Score),
            ["na_count"] = Format(score.NotAvailableChecks),
        };

        FinancialFigures? financial = shown.Financial;
        row["fin_group"] = financial is null ? string.Empty : shown.Group.ToString();
        row["fin_net_income"] = Format(financial?.AverageNetIncome);
        row["fin_economic_earnings"] = Format(financial?.AverageEconomicEarnings);
        row["fin_lower_earnings"] = Format(financial?.LowerEarnings);
        row["fin_roe_ni"] = Format(Fraction(financial?.RoeNetIncome.Value));
        row["fin_roe_econ"] = Format(Fraction(financial?.RoeEconomic.Value));
        row["fin_quality"] = Format(financial?.Quality);
        row["fin_book_multiple"] = Format(financial?.BookMultiple);
        row["fin_payout"] = Format(financial?.Payout);
        row["fin_book_growth"] = Format(financial?.Growth);
        row["fin_equity_to_assets_pct"] = Format(financial?.EquityToAssetsPct);
        row["fin_tangible_common_equity"] = Format(financial?.TangibleCommonEquity);

        for (int i = 0; i < NumChecks; i++) {
            row[CheckColumns[i]] = score.Checks[i].Outcome switch {
                CheckOutcome.Pass => "P",
                CheckOutcome.Fail => "F",
                _ => "N",
            };
        }

        return row;
    }

    /// <summary>A percent from the core (10 = 10%) as the fraction earlier snapshots hold (0.1).</summary>
    private static decimal? Fraction(decimal? pct) => pct / 100m;

    private static string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Format(decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
    private static string Format(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
    private static string Format(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);
}
