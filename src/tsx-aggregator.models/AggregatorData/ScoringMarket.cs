using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Input;

namespace tsx_aggregator.models;

/// <summary>
/// The market input for the shared core's Evaluate (Shared Scoring LLD 4.5 and 7.1): the price in the listing currency,
/// the share count, tsx's reporting-currency override, and the two rates Evaluate may need, taken from one month-end
/// snapshot for the whole request. The core judges the rates' age and refuses an invalid currency.
/// </summary>
public static class ScoringMarket {
    /// <summary>The currency of the USD book value floor (checks 2 and F-2).</summary>
    private const string FloorCurrency = "USD";

    /// <summary>A ".U" instrument trades in US dollars on the TSX (FFH.U, CEF.U); the rest, ".UN" units too, in CAD.</summary>
    public static string ListingCurrency(string instrumentSymbol) =>
        instrumentSymbol.EndsWith(".U", StringComparison.Ordinal) ? "USD" : "CAD";

    /// <param name="pricePerShare">In the listing currency; null or ≤ 0 = no quote.</param>
    /// <param name="reportingCurrencyOverride">reporting_currency_overrides' currency, or null.</param>
    /// <param name="rateOf">Units of the second currency per unit of the first; null = no rate (the snapshot's Get).</param>
    public static MarketInput Build(CompanyFigures figures, string instrumentSymbol, decimal? pricePerShare, long sharesOutstanding,
        string? reportingCurrencyOverride, DateOnly scoringDate, Func<string, string, FxConversion?> rateOf) {
        ArgumentNullException.ThrowIfNull(figures);
        ArgumentNullException.ThrowIfNull(rateOf);
        string priceCurrency = ListingCurrency(instrumentSymbol);
        string reportingCurrency = reportingCurrencyOverride ?? figures.ReportingCurrency;
        return new MarketInput(
            PricePerShare: pricePerShare,
            PriceDate: null, // the quote cache keeps no date, and Evaluate doesn't read it
            PriceCurrency: priceCurrency,
            SharesOutstanding: sharesOutstanding,
            ReportingToPrice: RateInto(reportingCurrency, priceCurrency, rateOf),
            UsdToPrice: RateInto(FloorCurrency, priceCurrency, rateOf),
            ReportingCurrencyOverride: reportingCurrencyOverride,
            ScoringDate: scoringDate);
    }

    /// <summary>
    /// Adds the currencies <see cref="Build"/> asks the snapshot for: the effective reporting currency (when it is a
    /// code), the listing currency, and USD for the floor.
    /// </summary>
    public static void AddCurrencies(ISet<string> currencies, CompanyFigures figures, string instrumentSymbol, string? reportingCurrencyOverride) {
        ArgumentNullException.ThrowIfNull(currencies);
        ArgumentNullException.ThrowIfNull(figures);
        string reportingCurrency = reportingCurrencyOverride ?? figures.ReportingCurrency;
        if (CurrencyCode.IsValid(reportingCurrency))
            _ = currencies.Add(reportingCurrency);
        _ = currencies.Add(ListingCurrency(instrumentSymbol));
        _ = currencies.Add(FloorCurrency);
    }

    /// <summary>Null when the currencies are equal (no conversion) or the first isn't a code (Evaluate refuses it).</summary>
    private static FxConversion? RateInto(string from, string priceCurrency, Func<string, string, FxConversion?> rateOf) =>
        from == priceCurrency || !CurrencyCode.IsValid(from) ? null : rateOf(from, priceCurrency);
}
