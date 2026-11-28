using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace tsx_aggregator.models;

/// <summary>
/// The fields read back from a serialized <see cref="CompanyReport"/> (the processed report JSON stored in
/// processed_instrument_reports) to build the gRPC reply and, from it, a <see cref="CompanyFullDetailReport"/>.
/// Each value is rounded to a whole number, matching the int64 fields of the gRPC reply. The nullable fields are null
/// when the report holds a JSON null (the source data didn't have the figure); reports written before W1 hold numbers.
/// </summary>
public sealed record ProcessedReportFields(
    long CurNumShares,
    long? CurTotalShareholdersEquity,
    long CurGoodwill,
    long CurIntangibles,
    long CurLongTermDebt,
    long? CurDividendsPaid,
    long? CurAdjustedRetainedEarnings,
    long? OldestRetainedEarnings,
    long? CurBookValue,
    long? AverageNetCashFlow,
    long? AverageOwnerEarnings,
    bool CurRetainedEarningsEstimated = false,
    bool OldestRetainedEarningsEstimated = false,
    long? RoeCashFlowNumerator = null,
    long? RoeCashFlowEquity = null,
    long? RoeOwnerEarningsNumerator = null,
    long? RoeOwnerEarningsEquity = null,
    IReadOnlyList<AnnualReturnOnEquity>? RoeOwnerEarningsByYear = null,
    string? ReportingCurrency = null,
    long CurShortTermDebt = 0,
    long? AverageDividendsPaid = null,
    long? LatestOwnerEarnings = null,
    long? LatestNetCashFlow = null) {

    /// <summary>The financial scorecard's inputs (V5); null in reports written before it.</summary>
    public FinancialInputs? Financial { get; init; }

    /// <summary>
    /// X1: the figures in the currency <paramref name="instrumentSymbol"/> trades in, at <paramref name="scoring"/>'s rates.
    /// The share count, the ROE by year (ratios) and <see cref="ReportingCurrency"/> stay as they are. Unchanged when the
    /// conversion is off, the reporting currency is not known or has no rate, or it is the listing currency.
    /// </summary>
    public ProcessedReportFields InListingCurrency(string instrumentSymbol, ScoringOptions scoring, string? currencyOverride = null) {
        string? currency = EffectiveCurrency(scoring, currencyOverride);
        ProcessedReportFields shown = currency == ReportingCurrency ? this : this with { ReportingCurrency = currency };
        decimal rate = CurrencyRate(instrumentSymbol, scoring, currencyOverride);
        if (rate == 1M)
            return shown;

        long Convert(long amount) => (long)Math.Round(amount * rate);
        long? ConvertOptional(long? amount) => amount is long a ? Convert(a) : null;
        return shown with {
            CurTotalShareholdersEquity = ConvertOptional(CurTotalShareholdersEquity),
            CurGoodwill = Convert(CurGoodwill),
            CurIntangibles = Convert(CurIntangibles),
            CurLongTermDebt = Convert(CurLongTermDebt),
            CurShortTermDebt = Convert(CurShortTermDebt),
            CurDividendsPaid = ConvertOptional(CurDividendsPaid),
            AverageDividendsPaid = ConvertOptional(AverageDividendsPaid),
            CurAdjustedRetainedEarnings = ConvertOptional(CurAdjustedRetainedEarnings),
            OldestRetainedEarnings = ConvertOptional(OldestRetainedEarnings),
            CurBookValue = ConvertOptional(CurBookValue),
            AverageNetCashFlow = ConvertOptional(AverageNetCashFlow),
            AverageOwnerEarnings = ConvertOptional(AverageOwnerEarnings),
            LatestOwnerEarnings = ConvertOptional(LatestOwnerEarnings),
            LatestNetCashFlow = ConvertOptional(LatestNetCashFlow),
            RoeCashFlowNumerator = ConvertOptional(RoeCashFlowNumerator),
            RoeCashFlowEquity = ConvertOptional(RoeCashFlowEquity),
            RoeOwnerEarningsNumerator = ConvertOptional(RoeOwnerEarningsNumerator),
            RoeOwnerEarningsEquity = ConvertOptional(RoeOwnerEarningsEquity),
            Financial = Financial?.Times(rate),
        };
    }

    /// <summary>
    /// X1: units of the listing currency per unit of the reporting currency, as <see cref="InListingCurrency"/> converts;
    /// 1 when the figures are not converted.
    /// </summary>
    public decimal CurrencyRate(string instrumentSymbol, ScoringOptions scoring, string? currencyOverride = null) =>
        scoring.ConvertToListingCurrency
            && scoring.CadPer(EffectiveCurrency(scoring, currencyOverride)) is decimal cadPerReported
            && scoring.CadPer(ListingCurrency(instrumentSymbol)) is decimal cadPerListed
                ? cadPerReported / cadPerListed
                : 1M;

    /// <summary>
    /// The reporting currency, or the override where TMX's tag is wrong (HMMC; reporting_currency_overrides); the
    /// override applies only while converting.
    /// </summary>
    private string? EffectiveCurrency(ScoringOptions scoring, string? currencyOverride) =>
        scoring.ConvertToListingCurrency && currencyOverride is not null ? currencyOverride : ReportingCurrency;

    /// <summary>A ".U" instrument trades in US dollars on the TSX (FFH.U, CEF.U); the rest, ".UN" units too, in CAD.</summary>
    public static string ListingCurrency(string instrumentSymbol) =>
        instrumentSymbol.EndsWith(".U", StringComparison.Ordinal) ? "USD" : "CAD";

    /// <summary>
    /// Reads the fields from a serialized processed report.
    /// </summary>
    /// <returns>False if any field is missing or not a number.</returns>
    /// <exception cref="JsonException">The report is not valid JSON.</exception>
    /// <exception cref="OverflowException">A field does not fit in a long.</exception>
    public static bool TryParse(string serializedReport, [NotNullWhen(true)] out ProcessedReportFields? fields) {
        using var doc = JsonDocument.Parse(serializedReport);
        JsonElement root = doc.RootElement;

        if (!GetDataPoint(root, "CurNumShares", out long curNumShares)
            || !GetNullableDataPoint(root, "CurTotalShareholdersEquity", out long? curTotalShareholdersEquity)
            || !GetDataPoint(root, "CurGoodwill", out long curGoodwill)
            || !GetDataPoint(root, "CurIntangibles", out long curIntangibles)
            || !GetDataPoint(root, "CurLongTermDebt", out long curLongTermDebt)
            || !GetNullableDataPoint(root, "CurDividendsPaid", out long? curDividendsPaid)
            || !GetNullableDataPoint(root, "CurAdjustedRetainedEarnings", out long? curAdjustedRetainedEarnings)
            || !GetNullableDataPoint(root, "OldestRetainedEarnings", out long? oldestRetainedEarnings)
            || !GetNullableDataPoint(root, "CurBookValue", out long? curBookValue)
            || !GetNullableDataPoint(root, "AverageNetCashFlow", out long? averageNetCashFlow)
            || !GetNullableDataPoint(root, "AverageOwnerEarnings", out long? averageOwnerEarnings)) {
            fields = null;
            return false;
        }

        // ROE inputs (B11). Reports written before B11 don't have them: use the old formula, average / current equity.
        long? roeCashFlowNumerator = averageNetCashFlow, roeCashFlowEquity = curTotalShareholdersEquity;
        long? roeOwnerEarningsNumerator = averageOwnerEarnings, roeOwnerEarningsEquity = curTotalShareholdersEquity;
        if (root.TryGetProperty("RoeCashFlowEquity", out _)
            && (!GetNullableDataPoint(root, "RoeCashFlowNumerator", out roeCashFlowNumerator)
                || !GetNullableDataPoint(root, "RoeCashFlowEquity", out roeCashFlowEquity)
                || !GetNullableDataPoint(root, "RoeOwnerEarningsNumerator", out roeOwnerEarningsNumerator)
                || !GetNullableDataPoint(root, "RoeOwnerEarningsEquity", out roeOwnerEarningsEquity))) {
            fields = null;
            return false;
        }

        // Optional: reports written before X3 don't have it, and score as before (long-term debt only) until a rebuild.
        long curShortTermDebt = 0;
        if (root.TryGetProperty("CurShortTermDebt", out _) && !GetDataPoint(root, "CurShortTermDebt", out curShortTermDebt)) {
            fields = null;
            return false;
        }

        // Optional: reports written before R94 don't have it. They keep the latest year's dividends, and score as
        // before, until a rebuild.
        long? averageDividendsPaid = curDividendsPaid;
        if (root.TryGetProperty("AverageDividendsPaid", out _) && !GetNullableDataPoint(root, "AverageDividendsPaid", out averageDividendsPaid)) {
            fields = null;
            return false;
        }

        // Optional: reports written before V2 don't have it, and score on the average alone until a rebuild.
        long? latestOwnerEarnings = null;
        if (root.TryGetProperty("LatestOwnerEarnings", out _) && !GetNullableDataPoint(root, "LatestOwnerEarnings", out latestOwnerEarnings)) {
            fields = null;
            return false;
        }

        // Optional, for display only: reports written before V6 don't have it.
        long? latestNetCashFlow = null;
        if (root.TryGetProperty("LatestNetCashFlow", out _) && !GetNullableDataPoint(root, "LatestNetCashFlow", out latestNetCashFlow)) {
            fields = null;
            return false;
        }

        fields = new ProcessedReportFields(
            curNumShares,
            curTotalShareholdersEquity,
            curGoodwill,
            curIntangibles,
            curLongTermDebt,
            curDividendsPaid,
            curAdjustedRetainedEarnings,
            oldestRetainedEarnings,
            curBookValue,
            averageNetCashFlow,
            averageOwnerEarnings,
            // Optional: reports written before decision 23 don't have the flags.
            GetFlag(root, "CurRetainedEarningsEstimated"),
            GetFlag(root, "OldestRetainedEarningsEstimated"),
            roeCashFlowNumerator,
            roeCashFlowEquity,
            roeOwnerEarningsNumerator,
            roeOwnerEarningsEquity,
            GetAnnualRoes(root, "RoeOwnerEarningsByYear"),
            // Optional: reports written before X1 don't have it.
            root.TryGetProperty("ReportingCurrency", out JsonElement currency) && currency.ValueKind == JsonValueKind.String
                ? currency.GetString()
                : null,
            curShortTermDebt,
            averageDividendsPaid,
            latestOwnerEarnings,
            latestNetCashFlow) {
            // Optional: reports written before V5 don't have them, and score on the ordinary scorecard until a rebuild.
            Financial = root.TryGetProperty("Financial", out JsonElement financial) && financial.ValueKind == JsonValueKind.Object
                ? financial.Deserialize<FinancialInputs>()
                : null,
        };
        return true;
    }

    /// <summary>Null when the report has no such field (written before C16): check 16 is then n/a until a rebuild.</summary>
    private static List<AnnualReturnOnEquity>? GetAnnualRoes(JsonElement root, string fieldName) {
        if (!root.TryGetProperty(fieldName, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
            return null;

        var years = new List<AnnualReturnOnEquity>();
        foreach (JsonElement year in array.EnumerateArray()) {
            DateOnly yearEnd = DateOnly.Parse(year.GetProperty("YearEnd").GetString()!, CultureInfo.InvariantCulture);
            decimal? roe = year.TryGetProperty("Roe", out JsonElement r) && r.ValueKind == JsonValueKind.Number ? r.GetDecimal() : null;
            years.Add(new AnnualReturnOnEquity(yearEnd, roe));
        }
        return years;
    }

    private static bool GetFlag(JsonElement root, string fieldName) =>
        root.TryGetProperty(fieldName, out JsonElement jsonVal) && jsonVal.ValueKind == JsonValueKind.True;

    /// <summary>Like <see cref="GetDataPoint"/>, but a JSON null reads as null instead of failing.</summary>
    private static bool GetNullableDataPoint(JsonElement root, string fieldName, out long? retVal) {
        if (root.TryGetProperty(fieldName, out JsonElement jsonVal) && jsonVal.ValueKind == JsonValueKind.Null) {
            retVal = null;
            return true;
        }

        bool ok = GetDataPoint(root, fieldName, out long value);
        retVal = ok ? value : null;
        return ok;
    }

    private static bool GetDataPoint(JsonElement root, string fieldName, out long retVal) {
        if (root.TryGetProperty(fieldName, out JsonElement jsonVal) && jsonVal.ValueKind == JsonValueKind.Number) {
            retVal = (long)Math.Round(jsonVal.GetDecimal(), 0, MidpointRounding.ToEven);
            return true;
        }

        retVal = 0;
        return false;
    }
}
