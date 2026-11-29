using System;
using System.Collections.Generic;
using System.Linq;

namespace tsx_aggregator.models;

/// <summary>One check of the financial scorecard, as the company page shows it.</summary>
/// <param name="Value">The figure the check judges, in <paramref name="Unit"/>; null when not available.</param>
/// <param name="Unit">"percent" (already times 100), "money", "times" or "years".</param>
/// <param name="OutOf">For a count: how many it is out of.</param>
public sealed record FinancialCheck(int Number, string Name, CheckResult Result, decimal? Value, string Unit, int? OutOf = null);

/// <summary>
/// V5: the 16 checks for banks, lenders, insurers and investment companies, whose operating cash flow is mostly deposits,
/// premiums or investments moving through. Earnings are net income to common and economic earnings (the change in
/// equity plus dividends less issuance), both without sale gains; each check uses the lower of them where one can be
/// dressed up. Agreed by the owner on 2026-11-23 ("TSX Scoring Model Improvements" 2.5), check 7 at 8%.
/// </summary>
public sealed class FinancialScorecard {
    /// <summary>The most recent years the averages are over; an average needs at least <see cref="MinYears"/>.</summary>
    public const int YearsConsidered = 5;
    public const int MinYears = 3;
    public const decimal RequiredReturnPct = 10M;
    public const decimal GrowthPct = 3M;
    public const decimal MaxBookMultiple = 3M;
    public const decimal MinEarningsYieldPct = 5M;
    public const decimal MinLowerEarningsYieldPct = 8M;
    public const decimal MaxEarningsYieldPct = 40M;
    public const decimal MaxPayout = 0.70M;
    public const decimal MinQuality = 0.80M;
    public const decimal MinBookGrowth = 0.07M;
    public const decimal MinRoe = 0.10M;
    public const decimal MinTangibleCommonEquity = 150_000_000M;

    public FinancialScorecard(FinancialGroup group, FinancialInputs inputs, CompanyFullDetailReport report) {
        Group = group;
        // Insurers' 2022 equity was reset by IFRS 17, so its change is not earnings
        List<FinancialYear> all = [.. inputs.Years.Select(y => group == FinancialGroup.Insurer && y.YearEnd.Year == 2022
            ? y with { EconomicEarnings = null } : y)];
        List<FinancialYear> years = [.. all.TakeLast(YearsConsidered)];

        EquityToAssetsPct = inputs.EquityToAssetsPct;
        TangibleCommonEquity = inputs.TangibleCommonEquity;
        NetIncome = Average(years.Select(y => y.NetIncome));
        EconomicEarnings = Average(years.Select(y => y.EconomicEarnings));
        AverageEquity = Average(years.Select(y => y.AverageCommonEquity));
        if (NetIncome is decimal netIncome && EconomicEarnings is decimal economic) {
            decimal lower = Math.Min(netIncome, economic);
            // A bank's or lender's latest year too, if lower (as V2); insurers' and investment companies' single years swing
            if (group is FinancialGroup.Bank or FinancialGroup.Lender && all.Count > 0 && all[^1].NetIncome is decimal latest)
                lower = Math.Min(lower, latest);
            LowerEarnings = lower;
        }
        RoeNetIncome = AverageEquity > 0 ? NetIncome / AverageEquity : null;
        RoeEconomic = AverageEquity > 0 ? EconomicEarnings / AverageEquity : null;
        if (RoeNetIncome is decimal roeNetIncome && RoeEconomic is decimal roeEconomic) {
            decimal roePct = 100M * Math.Min(roeNetIncome, roeEconomic);
            BookMultiple = Math.Clamp((roePct - GrowthPct) / (RequiredReturnPct - GrowthPct), 0M, MaxBookMultiple);
        }
        decimal? dividends = Average(years.Select(y => (decimal?)y.Dividends));
        Payout = LowerEarnings > 0 ? dividends / LowerEarnings : null;

        List<FinancialYear> both = [.. years.Where(y => y.NetIncome is not null && y.EconomicEarnings is not null && y.AverageCommonEquity > 0)];
        Quality = both.Count >= MinYears && both.Sum(y => y.NetIncome!.Value) is > 0 and decimal sum
            ? both.Sum(y => y.EconomicEarnings!.Value) / sum : null;
        BookPlusDividendsGrowth = CompoundGrowth(years);

        List<FinancialYear> roeYears = [.. years.Where(y => y.EconomicEarnings is not null && y.AverageCommonEquity is not null)];
        decimal hurdle = group is FinancialGroup.Bank or FinancialGroup.Lender ? MinRoe : 0M;
        RoeYearsConsidered = roeYears.Count >= MinYears ? roeYears.Count : null;
        RoeYearsAbove = RoeYearsConsidered is null ? null
            : roeYears.Count(y => y.AverageCommonEquity > 0 && y.EconomicEarnings / y.AverageCommonEquity > hurdle);

        decimal? marketCap = report.CurMarketCap;
        PriceToFairBook = BookMultiple is decimal multiple && TangibleCommonEquity > 0 && multiple > 0 ? marketCap / (multiple * TangibleCommonEquity) : null;
        if (BookMultiple is decimal m && TangibleCommonEquity is decimal tangible && LowerEarnings is decimal low && report.CurNumShares > 0)
            MaxPrice = Math.Min(m * tangible, 100M / report.MaxPriceTargetReturnPct * low) / report.CurNumShares;

        decimal? Yield(decimal? earnings) => marketCap is > 0 ? 100M * earnings / marketCap : null;
        decimal minEquityToAssets = group switch {
            FinancialGroup.Bank => 5M,
            FinancialGroup.Lender => 10M,
            FinancialGroup.Insurer => 5M,
            _ => 30M,
        };
        Checks = [
            new(1, $"Equity ÷ assets (less segregated funds) ≥ {minEquityToAssets}%",
                Check(EquityToAssetsPct, v => v >= minEquityToAssets), EquityToAssetsPct, "percent"),
            new(2, "Tangible common equity > $150M",
                TangibleCommonEquity is decimal t ? Check(t, v => v > MinTangibleCommonEquity) : report.DoesPassCheck_BookValueBigEnough,
                TangibleCommonEquity ?? report.CurBookValue, "money"),
            new(3, $"Market cap ≤ tangible book × (lower ROE − {GrowthPct}%) ÷ {RequiredReturnPct - GrowthPct}%, at most {MaxBookMultiple}×",
                BookMultiple is decimal bm && marketCap is decimal mc && TangibleCommonEquity is decimal tb
                    ? (tb > 0 && mc <= bm * tb ? CheckResult.Pass : CheckResult.Fail) : CheckResult.NotAvailable,
                PriceToFairBook, "times"),
            new(4, "Average net income > 0", Check(NetIncome, v => v > 0), NetIncome, "money"),
            new(5, "Average economic earnings > 0", Check(EconomicEarnings, v => v > 0), EconomicEarnings, "money"),
            new(6, $"Net income ÷ market cap > {MinEarningsYieldPct}%", Check(Yield(NetIncome), v => v > MinEarningsYieldPct), Yield(NetIncome), "percent"),
            // At least 8% (2026-11-29; was more than): the same comparison as the ordinary scorecard's checks 6 and 7
            new(7, $"Lower earnings ÷ market cap ≥ {MinLowerEarningsYieldPct}%",
                Check(Yield(LowerEarnings), v => v >= MinLowerEarningsYieldPct), Yield(LowerEarnings), "percent"),
            new(8, $"Net income ÷ market cap < {MaxEarningsYieldPct}%", Check(Yield(NetIncome), v => v < MaxEarningsYieldPct), Yield(NetIncome), "percent"),
            new(9, $"Dividends ÷ lower earnings ≤ {100M * MaxPayout:0}%",
                LowerEarnings is null ? CheckResult.NotAvailable : LowerEarnings <= 0 ? CheckResult.Fail : Check(Payout, v => v <= MaxPayout),
                100M * Payout, "percent"),
            new(10, $"Economic earnings ≥ {100M * MinQuality:0}% of net income",
                both.Count < MinYears ? CheckResult.NotAvailable : Quality >= MinQuality ? CheckResult.Pass : CheckResult.Fail,
                100M * Quality, "percent"),
            new(11, "Adjusted retained earnings > 0", report.DoesPassCheck_RetainedEarningsPositive, report.CurAdjustedRetainedEarnings, "money"),
            new(12, "At least 4 annual reports", report.DoesPassCheck_IsHistoryLongEnough, report.NumAnnualProcessedCashFlowReports, "years"),
            new(13, $"Book value plus dividends grows ≥ {100M * MinBookGrowth:0}% a year",
                Check(BookPlusDividendsGrowth, v => v >= MinBookGrowth), 100M * BookPlusDividendsGrowth, "percent"),
            new(14, $"ROE on net income > {100M * MinRoe:0}%", Check(RoeNetIncome, v => v > MinRoe), 100M * RoeNetIncome, "percent"),
            new(15, $"ROE on economic earnings > {100M * MinRoe:0}%", Check(RoeEconomic, v => v > MinRoe), 100M * RoeEconomic, "percent"),
            new(16, $"Economic ROE > {100M * hurdle:0}% in all but one of the last years",
                RoeYearsAbove is int above && RoeYearsConsidered is int considered
                    ? (above >= Math.Max(1, considered - 1) ? CheckResult.Pass : CheckResult.Fail) : CheckResult.NotAvailable,
                RoeYearsAbove, "years", RoeYearsConsidered),
        ];
    }

    public FinancialGroup Group { get; }
    public IReadOnlyList<FinancialCheck> Checks { get; }
    public decimal? EquityToAssetsPct { get; }
    public decimal? TangibleCommonEquity { get; }
    /// <summary>Averages over the last <see cref="YearsConsidered"/> years; null with fewer than <see cref="MinYears"/>.</summary>
    public decimal? NetIncome { get; }
    public decimal? EconomicEarnings { get; }
    public decimal? AverageEquity { get; }
    /// <summary>The lower of the two averages, and for banks and lenders of the latest year's net income.</summary>
    public decimal? LowerEarnings { get; }
    public decimal? RoeNetIncome { get; }
    public decimal? RoeEconomic { get; }
    /// <summary>What tangible book is worth at the lower ROE: (ROE - growth) / (required return - growth), 0 to 3.</summary>
    public decimal? BookMultiple { get; }
    /// <summary>Market cap over tangible book times <see cref="BookMultiple"/>: at most 1 passes check 3.</summary>
    public decimal? PriceToFairBook { get; }
    public decimal? Payout { get; }
    /// <summary>Economic earnings over net income, over the years with both.</summary>
    public decimal? Quality { get; }
    /// <summary>Compound yearly growth of book value plus dividends, from each year's economic earnings on its equity.</summary>
    public decimal? BookPlusDividendsGrowth { get; }
    public int? RoeYearsConsidered { get; }
    public int? RoeYearsAbove { get; }
    /// <summary>The lower of check 3's limit and the lower earnings at the max price's target return.</summary>
    public decimal? MaxPrice { get; }

    private static decimal? Average(IEnumerable<decimal?> values) {
        List<decimal> present = [.. values.OfType<decimal>()];
        return present.Count < MinYears ? null : present.Average();
    }

    private static decimal? CompoundGrowth(IEnumerable<FinancialYear> years) {
        List<FinancialYear> usable = [.. years.Where(y => y.EconomicEarnings is not null && y.AverageCommonEquity > 0)];
        if (usable.Count < MinYears)
            return null;
        decimal index = 1M;
        foreach (FinancialYear y in usable) {
            decimal average = y.AverageCommonEquity!.Value, economic = y.EconomicEarnings!.Value;
            decimal opening = Math.Max(0.25M * average, average - economic / 2);
            index *= Math.Max(0.01M, 1M + economic / opening);
        }
        return (decimal)Math.Pow((double)index, 1.0 / usable.Count) - 1M;
    }

    private static CheckResult Check(decimal? value, Func<decimal, bool> passes) =>
        value is decimal v ? (passes(v) ? CheckResult.Pass : CheckResult.Fail) : CheckResult.NotAvailable;
}
