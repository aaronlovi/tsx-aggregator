using System.Collections.Generic;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using System.IO;
using tsx_aggregator.models;
using tsx_ops;

namespace tsx_aggregator.tests;

/// <summary>
/// X1: a company's figures are in the currency it reports in (ABX, most miners: USD; WGX: AUD), its price in the
/// currency it trades in on the TSX (CAD, or USD for a ".U" listing). Before scoring, the figures are converted into the
/// listing currency at the configured rates, so price-to-book and the est. returns compare like with like.
/// </summary>
public class CurrencyConversionTests {
    private static readonly ProcessedReportFields UsdFields = new(
        CurNumShares: 1_000,
        CurTotalShareholdersEquity: 1_000,
        CurGoodwill: 100,
        CurIntangibles: 50,
        CurLongTermDebt: 200,
        CurDividendsPaid: 10,
        CurAdjustedRetainedEarnings: 300,
        OldestRetainedEarnings: -20,
        CurBookValue: 850,
        AverageNetCashFlow: 70,
        AverageOwnerEarnings: 90,
        RoeCashFlowNumerator: 400,
        RoeCashFlowEquity: 5_000,
        RoeOwnerEarningsNumerator: 450,
        RoeOwnerEarningsEquity: 5_000,
        RoeOwnerEarningsByYear: [new AnnualReturnOnEquity(new(2025, 12, 31), 0.12m)],
        ReportingCurrency: "USD",
        CurShortTermDebt: 30,
        AverageDividendsPaid: 8,
        LatestOwnerEarnings: 80,
        LatestNetCashFlow: 60);

    private static readonly ScoringOptions Rates = new() { CadPerUsd = 1.40m, CadPerAud = 0.95m, CadPerEur = 1.56m };

    [Fact]
    public void UsdReporter_CadListing_EveryAmountIsConverted() {
        ProcessedReportFields converted = UsdFields.InListingCurrency("ABX", Rates);

        _ = converted.Should().Be(UsdFields with {
            CurTotalShareholdersEquity = 1_400,
            CurGoodwill = 140,
            CurIntangibles = 70,
            CurLongTermDebt = 280,
            CurDividendsPaid = 14,
            CurAdjustedRetainedEarnings = 420,
            OldestRetainedEarnings = -28,
            CurBookValue = 1_190,
            AverageNetCashFlow = 98,
            AverageOwnerEarnings = 126,
            RoeCashFlowNumerator = 560,
            RoeCashFlowEquity = 7_000,
            RoeOwnerEarningsNumerator = 630,
            RoeOwnerEarningsEquity = 7_000,
            CurShortTermDebt = 42,
            AverageDividendsPaid = 11, // 11.2
            LatestOwnerEarnings = 112,
            LatestNetCashFlow = 84,
        }, "the share count, the ROE by year and the reporting currency stay as they are");
    }

    [Fact]
    public void UsdReporter_UsdListing_IsLeftAsIs() =>
        _ = UsdFields.InListingCurrency("FFH.U", Rates).Should().Be(UsdFields);

    [Fact]
    public void CadReporter_UsdListing_IsConvertedToUsd() {
        ProcessedReportFields cad = UsdFields with { ReportingCurrency = "CAD", CurBookValue = 1_400 };
        _ = cad.InListingCurrency("XYZ.U", Rates).CurBookValue.Should().Be(1_000);
    }

    [Fact]
    public void UnitsListedInCad_AreNotAUsdListing() =>
        _ = UsdFields.InListingCurrency("MHC.UN", Rates).CurBookValue.Should().Be(1_190);

    [Theory]
    [InlineData("AUD", 808)] // 850 x 0.95 = 807.5, to even
    [InlineData("EUR", 1_326)]
    public void OtherCurrencies_UseTheirRate(string currency, long expectedBookValue) =>
        _ = (UsdFields with { ReportingCurrency = currency }).InListingCurrency("WGX", Rates).CurBookValue.Should().Be(expectedBookValue);

    [Theory]
    [InlineData("GBP")]
    [InlineData("CAD")]
    [InlineData(null)]
    public void NoRateOrNoCurrency_IsLeftAsIs(string? currency) {
        ProcessedReportFields fields = UsdFields with { ReportingCurrency = currency };
        _ = fields.InListingCurrency("ABC", Rates).Should().Be(fields);
    }

    [Fact]
    public void SwitchedOff_IsLeftAsIs() =>
        _ = UsdFields.InListingCurrency("ABX", new ScoringOptions { ConvertToListingCurrency = false }).Should().Be(UsdFields);

    [Fact]
    public void MissingFiguresStayMissing() {
        ProcessedReportFields fields = UsdFields with { CurBookValue = null, AverageOwnerEarnings = null, LatestOwnerEarnings = null };
        ProcessedReportFields converted = fields.InListingCurrency("ABX", Rates);
        _ = converted.CurBookValue.Should().BeNull();
        _ = converted.AverageOwnerEarnings.Should().BeNull();
        _ = converted.LatestOwnerEarnings.Should().BeNull();
    }

    [Fact]
    public void Defaults_ConvertAtTheConfiguredRates() {
        var scoring = new ScoringOptions();
        _ = scoring.ConvertToListingCurrency.Should().BeTrue();
        _ = scoring.CadPerUsd.Should().Be(1.40m);
        _ = scoring.CadPerAud.Should().Be(0.95m);
        _ = scoring.CadPerEur.Should().Be(1.56m);
        _ = scoring.Validate().Should().BeNull();
    }

    [Theory]
    [InlineData(0, 0.95, 1.56)]
    [InlineData(1.40, -1, 1.56)]
    [InlineData(1.40, 0.95, 0)]
    public void Validate_RatesMustBePositive(double usd, double aud, double eur) =>
        _ = new ScoringOptions { CadPerUsd = (decimal)usd, CadPerAud = (decimal)aud, CadPerEur = (decimal)eur }
            .Validate().Should().Contain("Scoring:CadPer");

    [Fact]
    public void TsxOps_ReadsTheSameSettings() {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Scoring:ConvertToListingCurrency"] = "false",
            ["Scoring:CadPerUsd"] = "1.37",
            ["Scoring:CadPerAud"] = "0.9",
            ["Scoring:CadPerEur"] = "1.5",
        }).Build();
        ScoringOptions scoring = OpsContext.CreateForTests(configuration, new StringWriter()).GetScoringOptions();
        _ = scoring.ConvertToListingCurrency.Should().BeFalse();
        _ = scoring.CadPerUsd.Should().Be(1.37m);
        _ = scoring.CadPerAud.Should().Be(0.9m);
        _ = scoring.CadPerEur.Should().Be(1.5m);
    }

    // TMX's CURRENCY tag can be wrong on the latest sheet (HMMC: USD since 2025-12-31, its quarterly sheets say CAD);
    // the override comes from reporting_currency_overrides with the report's row

    [Fact]
    public void Override_ReplacesTheTaggedCurrency_AndIsShown() {
        ProcessedReportFields tagged = UsdFields with { ReportingCurrency = "CAD" };
        var scoring = new ScoringOptions { CadPerUsd = 1.40m };

        ProcessedReportFields converted = tagged.InListingCurrency("HMMC", scoring, currencyOverride: "USD");

        _ = converted.CurBookValue.Should().Be(1_190);
        _ = converted.ReportingCurrency.Should().Be("USD");
        _ = tagged.CurrencyRate("HMMC", scoring, currencyOverride: "USD").Should().Be(1.40m);
    }

    [Fact]
    public void Override_ToTheListingCurrency_IsNotConvertedButShown() {
        ProcessedReportFields shown = UsdFields.InListingCurrency("XYZ", new ScoringOptions(), currencyOverride: "CAD");

        _ = shown.CurBookValue.Should().Be(850);
        _ = shown.ReportingCurrency.Should().Be("CAD");
    }

    [Fact]
    public void Override_SwitchedOff_IsLeftAsIs() {
        ProcessedReportFields tagged = UsdFields with { ReportingCurrency = "CAD" };
        _ = tagged.InListingCurrency("HMMC", new ScoringOptions { ConvertToListingCurrency = false }, currencyOverride: "USD")
            .Should().Be(tagged);
    }

    [Fact]
    public void Override_ACurrencyWithoutARate_IsNotConverted() {
        ProcessedReportFields shown = UsdFields.InListingCurrency("XYZ", Rates, currencyOverride: "GBP");
        _ = shown.CurBookValue.Should().Be(850);
        _ = shown.ReportingCurrency.Should().Be("GBP");
    }
}
