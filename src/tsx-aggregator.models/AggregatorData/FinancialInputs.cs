using System.Collections.Generic;
using System.Linq;

namespace tsx_aggregator.models;

/// <summary>
/// One annual year behind the financial scorecard (V5), to common shareholders, with gains on businesses and property sold
/// taken out of both earnings figures. Null: the figure can't be trusted or is missing.
/// </summary>
/// <param name="NetIncome">Net income to common, cross-checked with EPS x shares and the cash-flow statement.</param>
/// <param name="EconomicEarnings">
/// Change in equity + common dividends - net common and preferred issuance: what net income should add up to, so a year
/// dressed up by an asset sale shows. Null when shares were issued for a takeover, or there is no opening equity.
/// </param>
/// <param name="AverageCommonEquity">Opening and closing equity less preferred shares, averaged; null without an opening.</param>
public sealed record FinancialYear(
    System.DateOnly YearEnd,
    decimal? NetIncome,
    decimal? EconomicEarnings,
    decimal? AverageCommonEquity,
    decimal Dividends);

/// <summary>
/// The inputs of the financial scorecard (V5), computed for every company with annual statements; only financial
/// companies are scored on them (<see cref="FinancialGroups"/>).
/// </summary>
/// <param name="Years">Oldest first.</param>
/// <param name="EquityToAssetsPct">Equity over assets less segregated funds, in percent, from the latest annual sheet.</param>
/// <param name="TangibleCommonEquity">Current equity less preferred shares, goodwill and intangibles.</param>
public sealed record FinancialInputs(
    IReadOnlyList<FinancialYear> Years,
    decimal? EquityToAssetsPct,
    decimal? TangibleCommonEquity) {

    /// <summary>The amounts times <paramref name="rate"/> (X1); the ratio stays.</summary>
    public FinancialInputs Times(decimal rate) => this with {
        Years = [.. Years.Select(y => y with {
            NetIncome = y.NetIncome * rate,
            EconomicEarnings = y.EconomicEarnings * rate,
            AverageCommonEquity = y.AverageCommonEquity * rate,
            Dividends = y.Dividends * rate,
        })],
        TangibleCommonEquity = TangibleCommonEquity * rate,
    };
}
