using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using InnoAndLogic.Scoring.Rules.Aggregation;
using tsx_aggregator.models;

namespace tsx_aggregator.tests;

/// <summary>
/// Pins the JSON contract of GET companies/{exchange}/{symbol} between the backend and the Angular app.
/// The same fixture file is used by deep-value's company.service.spec.ts, so a change on either side that
/// breaks the other fails a test. Set TSX_UPDATE_FIXTURES=1 to regenerate the fixture after a deliberate change.
/// </summary>
public class CompanyDetailsApiContractTests {
    private const string FixtureDirectory = "deep-value/src/testing";
    private const string FixtureFileName = "company-full-detail-report.json";
    private const string MissingDataFixtureFileName = "company-full-detail-report-missing-data.json";
    private const string FinancialFixtureFileName = "company-full-detail-report-financial.json";

    // ASP.NET Core controllers serialize with JsonSerializerDefaults.Web (camelCase names).
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private const decimal M = 1_000_000M;

    private static readonly CompanyListing ExampleListing = new(
        Exchange: "TSX", CompanySymbol: "EXMP", InstrumentSymbol: "EXMP", CompanyName: "Example Corp", InstrumentName: "Example Corp Common",
        PricePerShare: 25M, CurNumShares: 50_000_000, NumAnnualProcessedCashFlowReports: 6, ReportingCurrency: "CAD",
        MostRecentAnnualReportDate: new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.Zero),
        MostRecentQuarterlyReportDate: new DateTimeOffset(2026, 6, 30, 0, 0, 0, TimeSpan.Zero),
        LastUpdatedDate: new DateTimeOffset(2026, 8, 26, 2, 2, 35, TimeSpan.Zero));

    /// <summary>ROE (OE) of the last five years, most recent first: 12%, 11%, 9%, 13%, 10.5%, so 4 of 5 at 10% or more.</summary>
    private static RoeYear[] ExampleRoeYears() => [
        new(new DateOnly(2025, 12, 31), 120M * M, 1_000M * M, 12M),
        new(new DateOnly(2024, 12, 31), 110M * M, 1_000M * M, 11M),
        new(new DateOnly(2023, 12, 31), 90M * M, 1_000M * M, 9M),
        new(new DateOnly(2022, 12, 31), 130M * M, 1_000M * M, 13M),
        new(new DateOnly(2021, 12, 31), 105M * M, 1_000M * M, 10.5M),
    ];

    /// <summary>
    /// A fictional company, as the shared core scores it: 13 of 16. It fails both est. returns (4.8% and 7.2%, under the
    /// max price's 8%) and ROE from cash flow (6.7%); ROE from owner earnings is exactly 10%, which passes "≥ 10%"
    /// (tsx's own rule was "> 10%"); check 16 passes (4 of 5 years).
    /// </summary>
    private static CompanyFigures ExampleFigures() => new() {
        ReportingCurrency = "CAD",
        NewestReportDate = new DateOnly(2026, 6, 30),
        HistoryYears = 6,
        NewestYearEnd = new DateOnly(2025, 12, 31),
        LatestBalanceSheetDate = new DateOnly(2026, 6, 30),
        Equity = 900M * M,
        BookValue = 800M * M,
        LongTermDebt = 300M * M,
        TotalDebt = 300M * M,
        LatestDividendsPaid = 20M * M,
        AverageNetCashFlow = 40M * M,
        AverageDividends = 20M * M,
        AverageOwnerEarnings = 90M * M,
        LatestOwnerEarnings = 95M * M,
        LatestNetCashFlow = 30M * M,
        NetCashFlowYears = 5,
        OwnerEarningsYears = 5,
        // ROE over matched years (B11): 360M ÷ 5,400M from cash flow (NCF + dividends), 540M ÷ 5,400M from owner earnings.
        RoeCashFlow = new RoeResult(100M * 360M / 5_400M, false, 5, 360M * M, 5_400M * M, []),
        RoeOwnerEarnings = new RoeResult(10M, false, 5, 540M * M, 5_400M * M, ExampleRoeYears()),
        AdjustedRetainedEarnings = 400M * M,
        OldestRetainedEarnings = 250M * M,
    };

    internal static CompanyFullDetailReport SampleReport() => ScoredReports.Report(ExampleFigures(), ExampleListing);

    [Fact]
    public void SampleReport_ScoresThirteen() {
        CompanyFullDetailReport report = SampleReport();

        _ = report.OverallScore.Should().Be(13);
        _ = report.DoesPassCheck_EstNextYearTotalReturn_CashFlow_BigEnough.Should().Be(CheckResult.Fail);
        _ = report.DoesPassCheck_EstNextYeartotalReturn_OwnerEarnings_BigEnough.Should().Be(CheckResult.Fail);
        _ = report.DoesPassCheck_ROE_FromCashFlow_BigEnough.Should().Be(CheckResult.Fail);
        _ = report.DoesPassCheck_ROE_FromOwnerEarnings_BigEnough.Should().Be(CheckResult.Pass);
        _ = report.RoeOwnerEarningsYearsAbove10.Should().Be(4);
    }

    /// <summary>
    /// The sample company with no equity (so no book value), no latest year and no oldest retained earnings in the source
    /// data: checks 1, 2, 3, 10, 13, 14 and 15 are NotAvailable, and max price and upside are null (W1). Its current
    /// retained earnings are estimated (decision 23).
    /// </summary>
    internal static CompanyFullDetailReport MissingDataSampleReport() => ScoredReports.Report(ExampleFigures() with {
        Equity = null,
        BookValue = null,
        LatestOwnerEarnings = null,
        LatestNetCashFlow = null,
        OldestRetainedEarnings = null,
        CurrentRetainedEarningsEstimated = true,
        RoeCashFlow = RoeResult.Empty,
        RoeOwnerEarnings = new RoeResult(null, false, 5, 540M * M, 0M, ExampleRoeYears()),
    }, ExampleListing with { ReportingCurrency = null });

    [Fact]
    public void MissingDataSampleReport_HasNotAvailableChecks() {
        CompanyFullDetailReport report = MissingDataSampleReport();

        _ = report.NotAvailableCount.Should().Be(7);
        _ = report.OverallScore.Should().Be(7);
        _ = report.MaxPrice.Should().BeNull();
    }

    /// <summary>
    /// V5: a fictional bank on the financial scorecard, 13 of 16. Lower earnings 133M (economic), ROE 12.7%: it fails
    /// check 3 (market cap 2,000M over 1,150M × 1.38), check 7 (6.65%, under 8%) and check 16 (3 of 5 years).
    /// </summary>
    internal static CompanyFullDetailReport FinancialSampleReport() {
        CompanyFigures figures = ExampleFigures() with {
            Group = InnoAndLogic.Scoring.Rules.Common.FinancialGroup.Bank,
            NewestReportDate = new DateOnly(2026, 7, 31),
            HistoryYears = 5,
            Equity = 1_250M * M,
            BookValue = 1_150M * M,
            LongTermDebt = 20_000M * M,
            TotalDebt = 20_000M * M,
            AverageNetCashFlow = -300M * M,
            AverageOwnerEarnings = -250M * M,
            LatestOwnerEarnings = null,
            LatestNetCashFlow = null,
            LatestDividendsPaid = 55M * M,
            AverageDividends = 50M * M,
            RoeCashFlow = RoeResult.Empty,
            RoeOwnerEarnings = RoeResult.Empty,
            AdjustedRetainedEarnings = 700M * M,
            OldestRetainedEarnings = 400M * M,
            Financial = new FinancialFigures {
                AverageNetIncome = 150M * M,
                AverageEconomicEarnings = 133M * M,
                AverageCommonDividends = 50M * M,
                LatestNetIncome = 160M * M,
                LowerEarnings = 133M * M,
                RoeNetIncome = new RoeResult(100M * 150M / 1_050M, false, 5, 750M * M, 5_250M * M, []),
                RoeEconomic = new RoeResult(100M * 133M / 1_050M, false, 5, 665M * M, 5_250M * M, []),
                BookMultiple = (100M * 133M / 1_050M - 3M) / 7M,
                Payout = 50M / 133M,
                Quality = 133M / 150M,
                QualityYears = 5,
                Growth = 0.1329904232466M,
                GrowthYears = 5,
                ConsistencyYears = 5,
                ConsistencyPassingYears = 3,
                EquityToAssetsPct = 6.2M,
                TangibleCommonEquity = 1_150M * M,
            },
        };
        CompanyListing listing = ExampleListing with {
            CompanySymbol = "XBNK", InstrumentSymbol = "XBNK", CompanyName = "Example Bank", InstrumentName = "Example Bank Common",
            PricePerShare = 40M, NumAnnualProcessedCashFlowReports = 5,
            MostRecentAnnualReportDate = new DateTimeOffset(2025, 10, 31, 0, 0, 0, TimeSpan.Zero),
            MostRecentQuarterlyReportDate = new DateTimeOffset(2026, 7, 31, 0, 0, 0, TimeSpan.Zero),
        };
        return ScoredReports.Report(figures, listing);
    }

    [Fact]
    public void FinancialSampleReport_ScoresThirteen() {
        CompanyFullDetailReport report = FinancialSampleReport();

        _ = report.OverallScore.Should().Be(13);
        _ = report.FinancialScorecard!.Checks.Where(c => c.Result != CheckResult.Pass).Select(c => c.Number).Should().Equal(3, 7, 16);
    }

    [Fact]
    public void FinancialDetailsJson_MatchesSharedFixture() => AssertMatchesFixture(FinancialSampleReport(), FinancialFixtureFileName);

    [Fact]
    public void DetailsJson_MatchesSharedFixture() => AssertMatchesFixture(SampleReport(), FixtureFileName);

    [Fact]
    public void MissingDataDetailsJson_MatchesSharedFixture() => AssertMatchesFixture(MissingDataSampleReport(), MissingDataFixtureFileName);

    private static void AssertMatchesFixture(CompanyFullDetailReport report, string fixtureFileName) {
        string actualJson = JsonSerializer.Serialize(report, WebJsonOptions);
        string fixturePath = Path.Combine(FindRepoRoot(), FixtureDirectory, fixtureFileName);

        if (Environment.GetEnvironmentVariable("TSX_UPDATE_FIXTURES") == "1") {
            File.WriteAllText(fixturePath, actualJson + "\n");
            return;
        }

        JsonObject actual = JsonNode.Parse(actualJson)!.AsObject();
        JsonObject expected = JsonNode.Parse(File.ReadAllText(fixturePath))!.AsObject();

        _ = actual.Select(p => p.Key).Should().BeEquivalentTo(expected.Select(p => p.Key),
            "the Angular app binds to these property names; regenerate the fixture with TSX_UPDATE_FIXTURES=1 only for a deliberate API change");

        foreach ((string name, JsonNode? expectedValue) in expected) {
            JsonNode? actualValue = actual[name];
            if (expectedValue is JsonValue ev && ev.TryGetValue(out decimal expectedNumber)) {
                _ = actualValue!.GetValue<decimal>().Should().Be(expectedNumber, $"property {name}");
            } else {
                _ = JsonNode.DeepEquals(actualValue, expectedValue).Should().BeTrue($"property {name} should be {expectedValue?.ToJsonString()}, was {actualValue?.ToJsonString()}");
            }
        }
    }

    private static string FindRepoRoot() {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "deep-value")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not find the repo root (a directory containing deep-value/)");
    }
}
