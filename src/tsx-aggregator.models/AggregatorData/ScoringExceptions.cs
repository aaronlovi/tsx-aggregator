using System;
using System.Collections.Generic;

namespace tsx_aggregator.models;

/// <summary>
/// Per-instrument corrections to TMX's data that no general rule finds (Scoring Fixes Plan; Aaron, 2026-11-29: in code,
/// like <see cref="FinancialGroups"/>' exceptions). Keyed by instrument symbol.
/// </summary>
public static class ScoringExceptions {
    /// <summary>
    /// Instruments whose gains on sales count in full: V5's guard takes a gain above 75% of the year's net income for a
    /// data error (GWO, IAG), which would drop these real ones.
    /// </summary>
    private static readonly HashSet<string> SaleGainsTrusted = new(StringComparer.Ordinal) {
        "SFC", // 2023: the gain on buying ivari below book value, 448M, tagged GainLossOnSaleOfBusiness (V21)
    };

    /// <summary>Whether <paramref name="instrumentSymbol"/>'s gains on sales bypass V5's guard.</summary>
    public static bool AreSaleGainsTrusted(string instrumentSymbol) => SaleGainsTrusted.Contains(instrumentSymbol);

    /// <summary>
    /// Instruments whose TMX share count adds another class one for one: the factor turns it into the listed class's
    /// equivalents, so book per share and market value are the listed class's (V17).
    /// </summary>
    private static readonly Dictionary<string, decimal> ShareCountFactors = new(StringComparer.Ordinal) {
        // Class A 15.66M + Class J 6.11M (unlisted, each worth 1.134 Class A) = 22.59M A-equivalents for TMX's 21.77M
        ["CYB"] = 1.0376m,
    };

    /// <summary><paramref name="shares"/> in the listed class's equivalents: unchanged unless the instrument is listed.</summary>
    public static long EquivalentShares(string instrumentSymbol, long shares) =>
        ShareCountFactors.TryGetValue(instrumentSymbol, out decimal factor) ? (long)Math.Round(shares * factor) : shares;
}
