using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using tsx_aggregator.models;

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

/// <summary>
/// Turns the fields read back from a processed report into one snapshot row, building the
/// <see cref="CompanyFullDetailReport"/> with the same arguments as CompaniesController.GetCompany.
/// </summary>
internal static class SnapshotRowBuilder {
    public const string StatusOk = "ok";
    public const string StatusInvalid = "invalid";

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
    public static Dictionary<string, string> Build(SnapshotInstrument instrument, ProcessedReportFields reported, ScoringOptions scoring) {
        // In the currency the price is in, as tsx-aggregator sends them to the web API (X1)
        ProcessedReportFields fields = reported.InListingCurrency(instrument.InstrumentSymbol, scoring, instrument.ReportingCurrencyOverride);
        var report = new CompanyFullDetailReport(
            exchange: instrument.Exchange,
            companySymbol: instrument.CompanySymbol,
            instrumentSymbol: instrument.InstrumentSymbol,
            companyName: instrument.CompanyName,
            instrumentName: instrument.InstrumentName,
            pricePerShare: instrument.PricePerShare,
            curLongTermDebt: fields.CurLongTermDebt,
            curShortTermDebt: fields.CurShortTermDebt,
            curTotalShareholdersEquity: fields.CurTotalShareholdersEquity,
            curBookValue: fields.CurBookValue,
            curNumShares: fields.CurNumShares,
            averageNetCashFlow: fields.AverageNetCashFlow,
            averageOwnerEarnings: fields.AverageOwnerEarnings,
            latestOwnerEarnings: fields.LatestOwnerEarnings,
            latestNetCashFlow: fields.LatestNetCashFlow,
            curDividendsPaid: fields.CurDividendsPaid,
            averageDividendsPaid: fields.AverageDividendsPaid,
            curAdjustedRetainedEarnings: fields.CurAdjustedRetainedEarnings,
            oldestRetainedEarnings: fields.OldestRetainedEarnings,
            numAnnualProcessedCashFlowReports: instrument.NumAnnualCashFlowReports,
            roe: RoeInputs.From(fields),
            scoring: scoring,
            financialGroup: FinancialGroups.Of(instrument.InstrumentSymbol, instrument.Sector, instrument.Industry),
            financialInputs: fields.Financial);

        // Same order as CompanyFullDetailReport.OverallScore.
        CheckResult[] checks = report.AllChecks;

        int passCount = checks.Count(c => c == CheckResult.Pass);
        if (passCount != report.OverallScore) {
            throw new InvalidOperationException(
                $"Snapshot check list is out of sync with CompanyFullDetailReport.OverallScore for {instrument.InstrumentSymbol}: "
                + $"{passCount} checks passed but OverallScore is {report.OverallScore}");
        }

        var row = new Dictionary<string, string>(Columns.Count, StringComparer.Ordinal) {
            [Snapshot.InstrumentIdColumn] = Format(instrument.InstrumentId),
            [Snapshot.SymbolColumn] = instrument.InstrumentSymbol,
            ["company_name"] = instrument.CompanyName,
            [Snapshot.StatusColumn] = StatusOk,
            ["price_per_share"] = Format(instrument.PricePerShare),
            ["reporting_currency"] = fields.ReportingCurrency ?? string.Empty,
            ["sector"] = instrument.Sector ?? string.Empty,
            ["industry"] = instrument.Industry ?? string.Empty,
            ["num_shares"] = Format(fields.CurNumShares),
            ["cur_total_shareholders_equity"] = Format(fields.CurTotalShareholdersEquity),
            ["cur_book_value"] = Format(fields.CurBookValue),
            ["cur_long_term_debt"] = Format(fields.CurLongTermDebt),
            ["cur_short_term_debt"] = Format(fields.CurShortTermDebt),
            ["average_net_cash_flow"] = Format(fields.AverageNetCashFlow),
            ["average_owner_earnings"] = Format(fields.AverageOwnerEarnings),
            ["latest_owner_earnings"] = Format(fields.LatestOwnerEarnings),
            ["cur_dividends_paid"] = Format(fields.CurDividendsPaid),
            ["average_dividends_paid"] = Format(fields.AverageDividendsPaid),
            ["cur_adjusted_retained_earnings"] = Format(fields.CurAdjustedRetainedEarnings),
            ["oldest_retained_earnings"] = Format(fields.OldestRetainedEarnings),
            ["num_annual_cash_flow_reports"] = Format(instrument.NumAnnualCashFlowReports),
            ["debt_to_equity"] = Format(report.DebtToEquityRatio),
            ["price_to_book"] = Format(report.CurPriceToBookRatio),
            ["debt_to_book"] = Format(report.LongTermDebtToBookRatio),
            ["roe_cf"] = Format(report.ReturnOnEquity_FromCashFlow),
            ["roe_oe"] = Format(report.ReturnOnEquity_FromOwnerEarnings),
            ["roe_oe_years_above_10"] = report.RoeOwnerEarningsYearsAbove10 is int above ? Format(above) : string.Empty,
            ["est_return_cf_pct"] = Format(report.EstimatedNextYearTotalReturnPercentage_FromCashFlow),
            ["est_return_oe_pct"] = Format(report.EstimatedNextYearTotalReturnPercentage_FromOwnerEarnings),
            ["max_price"] = Format(report.MaxPrice),
            [Snapshot.ScoreColumn] = Format(report.OverallScore),
            ["na_count"] = Format(report.NotAvailableCount),
        };

        FinancialScorecard? financial = report.FinancialScorecard;
        row["fin_group"] = financial?.Group.ToString() ?? string.Empty;
        row["fin_net_income"] = Format(financial?.NetIncome);
        row["fin_economic_earnings"] = Format(financial?.EconomicEarnings);
        row["fin_lower_earnings"] = Format(financial?.LowerEarnings);
        row["fin_roe_ni"] = Format(financial?.RoeNetIncome);
        row["fin_roe_econ"] = Format(financial?.RoeEconomic);
        row["fin_quality"] = Format(financial?.Quality);
        row["fin_book_multiple"] = Format(financial?.BookMultiple);
        row["fin_payout"] = Format(financial?.Payout);
        row["fin_book_growth"] = Format(financial?.BookPlusDividendsGrowth);
        row["fin_equity_to_assets_pct"] = Format(financial?.EquityToAssetsPct);
        row["fin_tangible_common_equity"] = Format(financial?.TangibleCommonEquity);

        for (int i = 0; i < checks.Length; i++)
            row[CheckColumns[i]] = checks[i] switch {
                CheckResult.Pass => "P",
                CheckResult.Fail => "F",
                _ => "N",
            };

        return row;
    }

    private static string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Format(decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
    private static string Format(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
    private static string Format(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);
}
