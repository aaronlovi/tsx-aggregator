using System;
using System.Collections.Generic;
using System.Text.Json;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Input;
using tsx_aggregator.models;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// The market input tsx gives the shared core's Evaluate (Shared Scoring LLD 4.5 and 14.1, T7b2): the price in the
/// listing currency (USD for a ".U" listing), the share count, the override, and the two rates from the month-end
/// snapshot: reporting (the override, else the figures') to price, and USD to price.
/// </summary>
public class ScoringMarketTests {
    private static readonly DateOnly Today = new(2026, 11, 29);
    private static readonly FxConversion UsdToCad = new(1.3987m, new DateOnly(2026, 10, 30), "boc");
    private static readonly FxConversion EurToCad = new(1.6012m, new DateOnly(2026, 10, 30), "boc");
    private static readonly FxConversion CadToUsd = new(0.7149m, new DateOnly(2026, 10, 30), "boc");

    private readonly List<string> _asked = [];

    private FxConversion? RateOf(string from, string to) {
        _asked.Add(from + ">" + to);
        return (from, to) switch {
            ("USD", "CAD") => UsdToCad,
            ("EUR", "CAD") => EurToCad,
            ("CAD", "USD") => CadToUsd,
            _ => null,
        };
    }

    private static CompanyFigures Figures(string currency) => new() { ReportingCurrency = currency };

    [Fact]
    public void Build_WhenACadReporterTradesInCad_HasNoReportingRateAndTheUsdRateForTheFloor() {
        MarketInput market = ScoringMarket.Build(Figures("CAD"), "NMR.UN", 18.42m, 182_400_000, null, Today, RateOf);

        Assert.Equal(new MarketInput(18.42m, null, "CAD", 182_400_000, null, UsdToCad, null, Today), market);
        Assert.Equal(["USD>CAD"], _asked);
    }

    [Fact]
    public void Build_WhenAUsdReporterTradesInCad_ConvertsAtTheUsdRate() {
        MarketInput market = ScoringMarket.Build(Figures("USD"), "HMMC", 3m, 100, null, Today, RateOf);

        Assert.Equal(UsdToCad, market.ReportingToPrice);
        Assert.Equal(UsdToCad, market.UsdToPrice);
    }

    [Fact]
    public void Build_WhenThereIsAnOverride_ConvertsFromTheOverrideAndPassesIt() {
        MarketInput market = ScoringMarket.Build(Figures("CAD"), "BRAG", 3m, 100, "EUR", Today, RateOf);

        Assert.Equal(EurToCad, market.ReportingToPrice);
        Assert.Equal("EUR", market.ReportingCurrencyOverride);
    }

    [Fact]
    public void Build_WhenTheOverrideIsTheListingCurrency_HasNoReportingRate() {
        MarketInput market = ScoringMarket.Build(Figures("USD"), "HMMC", 3m, 100, "CAD", Today, RateOf);

        Assert.Null(market.ReportingToPrice);
        Assert.Equal(["USD>CAD"], _asked);
    }

    [Fact]
    public void Build_WhenAUsdReporterTradesInUsd_HasNeitherRate() {
        MarketInput market = ScoringMarket.Build(Figures("USD"), "FFH.U", 900m, 22_000_000, null, Today, RateOf);

        Assert.Equal("USD", market.PriceCurrency);
        Assert.Null(market.ReportingToPrice);
        Assert.Null(market.UsdToPrice);
        Assert.Empty(_asked);
    }

    [Fact]
    public void Build_WhenACadReporterTradesInUsd_ConvertsCadToUsd() {
        MarketInput market = ScoringMarket.Build(Figures("CAD"), "CEF.U", 30m, 100, null, Today, RateOf);

        Assert.Equal(CadToUsd, market.ReportingToPrice);
        Assert.Null(market.UsdToPrice);
    }

    [Fact]
    public void Build_WhenTheSnapshotHasNoRate_LeavesItNull() {
        MarketInput market = ScoringMarket.Build(Figures("AUD"), "WGX", 5m, 100, null, Today, RateOf);

        Assert.Null(market.ReportingToPrice);
        Assert.Equal(UsdToCad, market.UsdToPrice);
    }

    [Fact]
    public void Build_WhenTheReportingCurrencyIsNotACode_DoesNotAskForItsRate() {
        MarketInput market = ScoringMarket.Build(Figures(""), "NMR.UN", 5m, 100, null, Today, RateOf);

        Assert.Null(market.ReportingToPrice);
        Assert.Equal(["USD>CAD"], _asked);
    }

    [Fact]
    public void Build_WhenThereIsNoPrice_PassesItAsNoQuote() {
        MarketInput market = ScoringMarket.Build(Figures("CAD"), "CSH", null, 100, null, Today, RateOf);

        Assert.Null(market.PricePerShare);
    }

    [Fact]
    public void AddCurrencies_WhenGivenFiguresAndAnOverride_AddsTheEffectiveAndPriceCurrencies() {
        var currencies = new HashSet<string>(StringComparer.Ordinal);

        ScoringMarket.AddCurrencies(currencies, Figures("CAD"), "BRAG", "EUR");
        ScoringMarket.AddCurrencies(currencies, Figures("AUD"), "FFH.U", null);
        ScoringMarket.AddCurrencies(currencies, Figures(""), "NMR.UN", null);

        Assert.Equal(["AUD", "CAD", "EUR", "USD"], new SortedSet<string>(currencies, StringComparer.Ordinal));
    }

    [Fact]
    public void AddCurrencies_WhenGivenAnyCompany_AlwaysAddsUsdForTheFloor() {
        var currencies = new HashSet<string>(StringComparer.Ordinal);

        ScoringMarket.AddCurrencies(currencies, Figures("CAD"), "NMR.UN", null);

        Assert.Equal(["CAD", "USD"], new SortedSet<string>(currencies, StringComparer.Ordinal));
    }

    // ---- The stored figures ----

    [Fact]
    public void ReadScoringFigures_WhenTheReportHasThem_GivesThemBack() {
        var report = new CompanyReport("NMR", "Northern Maple", "TSX", 100) {
            ScoringFigures = new CompanyFigures { ReportingCurrency = "USD", Equity = 12.5m, LatestBalanceSheetDate = Today },
        };

        CompanyFigures? figures = CompanyReport.ReadScoringFigures(JsonSerializer.Serialize(report));

        Assert.Equal(JsonSerializer.Serialize(report.ScoringFigures), JsonSerializer.Serialize(figures));
    }

    [Fact]
    public void ReadScoringFigures_WhenTheReportHasNone_GivesNull() {
        var report = new CompanyReport("NMR", "Northern Maple", "TSX", 100);

        Assert.Null(CompanyReport.ReadScoringFigures(JsonSerializer.Serialize(report)));
    }

    [Fact]
    public void ReadScoringFigures_WhenTheReportPredatesThem_GivesNull() =>
        Assert.Null(CompanyReport.ReadScoringFigures("{\"CurNumShares\":100}"));

    [Fact]
    public void ReadScoringFigures_WhenTheFiguresAreNotAnObject_Throws() =>
        Assert.ThrowsAny<JsonException>(() => CompanyReport.ReadScoringFigures("{\"ScoringFigures\":5}"));

    [Fact]
    public void ReadScoringFigures_WhenTheFiguresAreAnotherVersion_GivesNull() {
        var report = new CompanyReport("NMR", "Northern Maple", "TSX", 100) {
            ScoringFigures = new CompanyFigures { Version = CompanyFigures.CurrentVersion + 1, ReportingCurrency = "CAD", LatestBalanceSheetDate = Today },
        };

        Assert.Null(CompanyReport.ReadScoringFigures(JsonSerializer.Serialize(report)));
    }

    [Fact]
    public void Serialize_WhenTheReportUsesOtherOptions_WritesTheFiguresInTheCoresFixedForm() {
        var report = new CompanyReport("NMR", "Northern Maple", "TSX", 100) {
            ScoringFigures = new CompanyFigures { ReportingCurrency = "USD", Equity = 12.5m, LatestBalanceSheetDate = Today },
        };

        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.Equal(CompanyFiguresJson.Serialize(report.ScoringFigures), doc.RootElement.GetProperty("scoringFigures").GetRawText());
        Assert.Equal(12.5m, CompanyReport.ReadScoringFigures(JsonSerializer.Serialize(report))!.Equity);
    }

    [Theory]
    [InlineData("ABC", "CAD")]
    [InlineData("FFH.U", "USD")]
    [InlineData("BIP.UN", "CAD")]
    public void ListingCurrency_WhenGivenASymbol_GivesItsTradingCurrency(string symbol, string expected) {
        Assert.Equal(expected, ScoringMarket.ListingCurrency(symbol));
    }
}
