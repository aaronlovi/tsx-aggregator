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
}
