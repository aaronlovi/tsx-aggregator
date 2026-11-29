using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace tsx_aggregator.models;

/// <summary>
/// The two fields of a stored processed report (a serialized <see cref="CompanyReport"/>) that the reply needs besides
/// the core's figures: the share count (the market cap and the core's market input) and TMX's reporting-currency tag.
/// Other fields of older reports are ignored; their figures come from <see cref="CompanyReport.ScoringFigures"/>.
/// </summary>
/// <param name="CurNumShares">Shares outstanding, rounded half to even to a whole number.</param>
/// <param name="ReportingCurrency">The currency of the newest complete report set as TMX tags it; null = not known.</param>
public sealed record ProcessedReportFields(long CurNumShares, string? ReportingCurrency) {
    /// <summary>Reads the fields from a serialized processed report.</summary>
    /// <returns>False if the share count is missing or not a number.</returns>
    /// <exception cref="JsonException">The report is not valid JSON.</exception>
    /// <exception cref="OverflowException">The share count does not fit in a long.</exception>
    public static bool TryParse(string serializedReport, [NotNullWhen(true)] out ProcessedReportFields? fields) {
        using var doc = JsonDocument.Parse(serializedReport);
        JsonElement root = doc.RootElement;

        if (!root.TryGetProperty("CurNumShares", out JsonElement shares) || shares.ValueKind != JsonValueKind.Number) {
            fields = null;
            return false;
        }

        string? reportingCurrency = root.TryGetProperty("ReportingCurrency", out JsonElement currency) && currency.ValueKind == JsonValueKind.String
            ? currency.GetString()
            : null;
        fields = new ProcessedReportFields((long)Math.Round(shares.GetDecimal(), 0, MidpointRounding.ToEven), reportingCurrency);
        return true;
    }
}
