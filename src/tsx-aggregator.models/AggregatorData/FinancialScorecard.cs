using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Evaluation;
using CoreCheckResult = InnoAndLogic.Scoring.Rules.Evaluation.CheckResult;

namespace tsx_aggregator.models;

/// <summary>One check of the financial scorecard, as the company page shows it.</summary>
/// <param name="Number">1 to 16 on the financial scorecard.</param>
/// <param name="Name">The shared core's name for the check.</param>
/// <param name="Threshold">The core's pass condition for display, such as "≥ 5" or "≤ 0.7".</param>
/// <param name="Result">Pass, Fail or NotAvailable.</param>
/// <param name="Value">The figure the check judges, in <paramref name="Unit"/>; null when not available.</param>
/// <param name="Unit">"percent" (10 = 10%), "money" (the display currency), "times", "ratio" (0.7 = 70%) or "years".</param>
/// <param name="OutOf">For a count of years: how many years it is out of; null otherwise.</param>
public sealed record FinancialCheck(int Number, string Name, string Threshold, CheckResult Result, decimal? Value, string Unit, int? OutOf = null);

/// <summary>
/// The financial scorecard (V5) of a bank, lender, insurer or investment company, as the shared core scored it (Shared
/// Scoring LLD 7.3, T8a): its 16 checks and the figures behind them. Amounts are in the display currency; ROE, payout,
/// quality and growth are fractions, as the API has always served them.
/// </summary>
public sealed class FinancialScorecard {
    /// <summary>Each check's unit, by number (the core's figure for it).</summary>
    private static readonly string[] Units = [
        "percent", "money", "times", "money", "money", "percent", "percent", "percent", "ratio", "ratio", "money", "years", "ratio", "percent",
        "percent", "years",
    ];

    private const int ConsistencyCheck = 16;
    private const int PriceCheck = 3;
    private const int EarningsYieldCheck = 6;
    private const int LowerEarningsYieldCheck = 7;

    /// <param name="score">A score on a financial scorecard.</param>
    public FinancialScorecard(ScoreResult score) {
        ArgumentNullException.ThrowIfNull(score);
        Group = score.Scorecard switch {
            Scorecard.Bank => FinancialGroup.Bank,
            Scorecard.Lender => FinancialGroup.Lender,
            Scorecard.Insurer => FinancialGroup.Insurer,
            Scorecard.Investment => FinancialGroup.Investment,
            _ => throw new ArgumentException("Not a financial scorecard: " + score.Scorecard, nameof(score)),
        };

        FinancialFigures financial = score.DisplayFigures.Financial ?? new FinancialFigures();
        var checks = new List<FinancialCheck>(score.Checks.Count);
        foreach (CoreCheckResult check in score.Checks) {
            checks.Add(new FinancialCheck(check.Number, check.Name, check.Threshold, CheckResults.From(check.Outcome), check.Figure,
                Units[check.Number - 1], check.Number == ConsistencyCheck && check.Outcome != CheckOutcome.NotAvailable ? financial.ConsistencyYears : null));
        }
        Checks = checks;

        CoreCheckResult consistency = score.Checks[ConsistencyCheck - 1];
        bool consistencyJudged = consistency.Outcome != CheckOutcome.NotAvailable;
        EquityToAssetsPct = financial.EquityToAssetsPct;
        TangibleCommonEquity = financial.TangibleCommonEquity;
        NetIncome = financial.AverageNetIncome;
        EconomicEarnings = financial.AverageEconomicEarnings;
        AverageEquity = financial.RoeNetIncome.EnteringYears > 0
            ? financial.RoeNetIncome.SumAverageEquity / financial.RoeNetIncome.EnteringYears : null;
        LowerEarnings = financial.LowerEarnings;
        RoeNetIncome = financial.RoeNetIncome.Value / 100m;
        RoeEconomic = financial.RoeEconomic.Value / 100m;
        BookMultiple = financial.BookMultiple;
        // Check 3's figure is market cap ÷ tangible book, both in the price currency
        PriceToFairBook = BookMultiple is decimal multiple && multiple > 0m ? score.Checks[PriceCheck - 1].Figure / multiple : null;
        Payout = financial.Payout;
        Quality = financial.Quality;
        BookPlusDividendsGrowth = financial.Growth;
        RoeYearsConsidered = consistencyJudged ? financial.ConsistencyYears : null;
        RoeYearsAbove = consistencyJudged ? financial.ConsistencyPassingYears : null;
        MaxPrice = score.MaxPrice;
        EarningsYieldPct = score.Checks[EarningsYieldCheck - 1].Figure;
        LowerEarningsYieldPct = score.Checks[LowerEarningsYieldCheck - 1].Figure;
    }

    /// <summary>Bank, Lender, Insurer or Investment.</summary>
    public FinancialGroup Group { get; }

    /// <summary>The 16 checks, numbered 1 to 16.</summary>
    public IReadOnlyList<FinancialCheck> Checks { get; }

    /// <summary>Equity ÷ assets less segregated funds, in percent; null when not known.</summary>
    public decimal? EquityToAssetsPct { get; }

    /// <summary>Tangible common equity; null when not known.</summary>
    public decimal? TangibleCommonEquity { get; }

    /// <summary>Average net income to common, less sale gains; null below the minimum years.</summary>
    public decimal? NetIncome { get; }

    /// <summary>Average economic earnings; null below the minimum years.</summary>
    public decimal? EconomicEarnings { get; }

    /// <summary>The average common equity of the years ROE on net income is over; null without such years.</summary>
    public decimal? AverageEquity { get; }

    /// <summary>The lower of the two averages (for banks and lenders, also the latest net income); null without both.</summary>
    public decimal? LowerEarnings { get; }

    /// <summary>ROE on net income, as a fraction; null when not computed.</summary>
    public decimal? RoeNetIncome { get; }

    /// <summary>ROE on economic earnings, as a fraction; null when not computed.</summary>
    public decimal? RoeEconomic { get; }

    /// <summary>The price-to-tangible-book multiple check 3 allows, 0 to 3; null without both ROEs.</summary>
    public decimal? BookMultiple { get; }

    /// <summary>Market cap over tangible book times <see cref="BookMultiple"/>: at most 1 passes check 3; null when not computed.</summary>
    public decimal? PriceToFairBook { get; }

    /// <summary>Average common dividends ÷ lower earnings, as a fraction; null when lower earnings are null or ≤ 0.</summary>
    public decimal? Payout { get; }

    /// <summary>Economic earnings ÷ net income over the years with both, as a fraction; null below the minimum years.</summary>
    public decimal? Quality { get; }

    /// <summary>Yearly growth of book value plus dividends, as a fraction; null below the minimum years.</summary>
    public decimal? BookPlusDividendsGrowth { get; }

    /// <summary>The years check 16 looks at; null when it is n/a.</summary>
    public int? RoeYearsConsidered { get; }

    /// <summary>The years among them whose economic ROE passes; null when check 16 is n/a.</summary>
    public int? RoeYearsAbove { get; }

    /// <summary>The highest price per share the scorecard accepts; null when not computed.</summary>
    public decimal? MaxPrice { get; }

    /// <summary>
    /// Check 6's figure: average net income ÷ market cap, in percent (10 = 10%); null without the market cap or the rate.
    /// For the company lists; not serialized, since the page has it as check 6's value.
    /// </summary>
    [JsonIgnore]
    public decimal? EarningsYieldPct { get; }

    /// <summary>Check 7's figure: lower earnings ÷ market cap, in percent; null when not computed. For the lists, as <see cref="EarningsYieldPct"/>.</summary>
    [JsonIgnore]
    public decimal? LowerEarningsYieldPct { get; }
}
