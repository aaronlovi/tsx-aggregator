using System;
using System.Collections.Generic;
using System.Text.Json;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Evaluation;
using InnoAndLogic.Scoring.Rules.Input;
using tsx_aggregator.models;
using tsx_aggregator.Services;
using tsx_aggregator.shared;
using Xunit;
using CoreFinancialGroup = InnoAndLogic.Scoring.Rules.Common.FinancialGroup;
using CoreCheckResult = InnoAndLogic.Scoring.Rules.Evaluation.CheckResult;

namespace tsx_aggregator.tests;

/// <summary>
/// The shared core's <see cref="ScoreResult"/> over gRPC (Shared Scoring LLD 14.1, T7): <see cref="ScoreResultMessages"/>
/// maps it to the <see cref="ScoreResultMsg"/> message and back, every field, nulls kept as unset fields.
/// </summary>
public class ScoreResultMessagesTests {
    private static RoeResult Roe(decimal? value, bool signFail, decimal pct) => new(value, signFail, 2, 310.5m, 2_900.25m, [
        new RoeYear(new DateOnly(2025, 12, 31), 160.5m, 1_500.125m, pct),
        new RoeYear(new DateOnly(2024, 12, 31), 150m, 1_400.125m, null),
    ]);

    private static CompanyFigures FullFigures() => new() {
        Version = CompanyFigures.CurrentVersion,
        ReportingCurrency = "USD",
        Group = CoreFinancialGroup.Insurer,
        NewestReportDate = new DateOnly(2026, 9, 30),
        HistoryYears = 5,
        NewestYearEnd = new DateOnly(2025, 12, 31),
        LatestBalanceSheetDate = new DateOnly(2026, 9, 30),
        Equity = 2_310_500_000.4m,
        Goodwill = 412_000_000m,
        Intangibles = 96_300_000m,
        BookValue = 1_802_200_000.4m,
        LongTermDebt = 845_000_000m,
        CurrentDebt = 120_000_000m,
        TotalDebt = 965_000_000m,
        LatestDividendsPaid = 61_200_000m,
        AverageNetCashFlow = -12_500_000.123456789m,
        AverageDividends = 40_400_000m,
        AverageOwnerEarnings = 198_000_000m,
        LatestOwnerEarnings = -7_500_000m,
        LatestNetCashFlow = 3_200_000m,
        NetCashFlowYears = 4,
        OwnerEarningsYears = 5,
        RoeCashFlow = Roe(10.7m, false, 10.699m),
        RoeOwnerEarnings = Roe(-3.25m, true, -1.5m),
        AdjustedRetainedEarnings = 1_120_000_000m,
        OldestRetainedEarnings = -40_000_000m,
        CurrentRetainedEarningsEstimated = true,
        OldestRetainedEarningsEstimated = false,
        Financial = new FinancialFigures {
            AverageNetIncome = 100m,
            AverageEconomicEarnings = 90m,
            AverageCommonDividends = 30m,
            LatestNetIncome = 110m,
            LowerEarnings = 90m,
            RoeNetIncome = Roe(12m, false, 12.5m),
            RoeEconomic = Roe(11m, false, 11.5m),
            BookMultiple = 1.5m,
            Payout = 0.333333333m,
            Quality = 0.9m,
            QualityYears = 5,
            QualityDenominatorNonPositive = true,
            Growth = 0.071m,
            GrowthYears = 4,
            ConsistencyYears = 5,
            ConsistencyPassingYears = 4,
            EquityToAssetsPct = 11.25m,
            NetAssetsNonPositive = true,
            TangibleCommonEquity = 1_700_000_000m,
            Years = [
                new FinancialYearFigures(new DateOnly(2025, 12, 31), 105m, 95m, 1_000m),
                new FinancialYearFigures(new DateOnly(2024, 12, 31), null, null, null),
            ],
        },
        Years = [
            new YearFigures(new DateOnly(2025, 12, 31), 3_200_000m, -7_500_000m, 20m, 15m),
            new YearFigures(new DateOnly(2024, 12, 31), null, null, null, null),
        ],
    };

    private static ScoreResult FullResult() => new(
        Scorecard: Scorecard.Insurer,
        Checks: [
            new CoreCheckResult(1, "Capital", 11.25m, ">= 5", CheckOutcome.Pass),
            new CoreCheckResult(2, "Size", null, "> 150M USD", CheckOutcome.NotAvailable),
            new CoreCheckResult(3, "Price", 0.5m, "<= multiple", CheckOutcome.Fail),
        ],
        Score: 1,
        ComputableChecks: 2,
        NotAvailableChecks: 1,
        MarketCap: 3_000_000_000m,
        DebtToEquity: 0.417658m,
        PriceToBook: 1.66m,
        DebtToBook: 0.53m,
        EstimatedReturnCashFlow: 0.93m,
        EstimatedReturnOwnerEarnings: -0.25m,
        MaxPrice: 12.345m,
        PercentageUpside: -38.2m,
        IsStale: true,
        FxMissing: false,
        ReportingToPriceUsed: new FxConversion(1.3987m, new DateOnly(2026, 10, 30), "boc"),
        UsdToPriceUsed: new FxConversion(1.3987m, new DateOnly(2026, 10, 30), "boc"),
        DisplayFigures: FullFigures(),
        DisplayCurrency: "CAD");

    /// <summary>The core's own serialization: records with lists compare by reference, their JSON by value.</summary>
    private static string Json(ScoreResult result) => JsonSerializer.Serialize(result);

    [Fact]
    public void ToScoreResult_WhenEveryFieldIsSet_GivesTheResultBack() {
        ScoreResult original = FullResult();

        ScoreResult roundTripped = ScoreResultMessages.ToScoreResult(ScoreResultMessages.ToMessage(original));

        Assert.Equal(Json(original), Json(roundTripped));
    }

    [Fact]
    public void ToScoreResult_WhenEveryOptionalFieldIsNull_GivesTheResultBack() {
        ScoreResult original = FullResult() with {
            Checks = [new CoreCheckResult(12, "History", null, ">= 4", CheckOutcome.NotAvailable)],
            MarketCap = null, DebtToEquity = null, PriceToBook = null, DebtToBook = null,
            EstimatedReturnCashFlow = null, EstimatedReturnOwnerEarnings = null, MaxPrice = null, PercentageUpside = null,
            FxMissing = true, ReportingToPriceUsed = null, UsdToPriceUsed = null,
            DisplayFigures = new CompanyFigures {
                ReportingCurrency = "EUR", Group = CoreFinancialGroup.None, LatestBalanceSheetDate = new DateOnly(2026, 6, 30),
                OldestRetainedEarningsEstimated = true,
            },
            DisplayCurrency = "EUR",
        };

        ScoreResultMsg message = ScoreResultMessages.ToMessage(original);
        ScoreResult roundTripped = ScoreResultMessages.ToScoreResult(message);

        Assert.Equal(Json(original), Json(roundTripped));
        Assert.Null(message.MarketCap);
        Assert.Null(message.ReportingToPriceUsed);
        Assert.Null(message.DisplayFigures.Financial);
        Assert.Null(message.DisplayFigures.Equity);
        Assert.Equal("", message.DisplayFigures.NewestReportDate);
    }

    [Fact]
    public void ToMessage_WhenGivenAFullResult_WritesDatesAsIsoAndEnumsByName() {
        ScoreResultMsg message = ScoreResultMessages.ToMessage(FullResult());

        Assert.Equal(ScorecardMsg.Insurer, message.Scorecard);
        Assert.Equal(CoreFinancialGroup.Insurer.ToString(), message.DisplayFigures.Group.ToString());
        Assert.Equal(CheckOutcomeMsg.NotAvailable, message.Checks[1].Outcome);
        Assert.Equal("2026-09-30", message.DisplayFigures.NewestReportDate);
        Assert.Equal("2026-10-30", message.ReportingToPriceUsed.RateDate);
        Assert.Equal(1.3987m, (decimal)message.ReportingToPriceUsed.Rate);
        Assert.Equal(2, message.DisplayFigures.RoeOwnerEarnings.Years.Count);
    }

    [Theory]
    [InlineData(Scorecard.Ordinary)]
    [InlineData(Scorecard.Bank)]
    [InlineData(Scorecard.Lender)]
    [InlineData(Scorecard.Insurer)]
    [InlineData(Scorecard.Investment)]
    public void ToScoreResult_WhenGivenEachScorecard_KeepsIt(Scorecard scorecard) {
        ScoreResult roundTripped = ScoreResultMessages.ToScoreResult(ScoreResultMessages.ToMessage(FullResult() with { Scorecard = scorecard }));

        Assert.Equal(scorecard, roundTripped.Scorecard);
    }

    [Theory]
    [InlineData(CoreFinancialGroup.None)]
    [InlineData(CoreFinancialGroup.Bank)]
    [InlineData(CoreFinancialGroup.Lender)]
    [InlineData(CoreFinancialGroup.Insurer)]
    [InlineData(CoreFinancialGroup.Investment)]
    public void ToScoreResult_WhenGivenEachGroup_KeepsIt(CoreFinancialGroup group) {
        ScoreResult result = FullResult();
        result = result with { DisplayFigures = result.DisplayFigures with { Group = group } };

        ScoreResult roundTripped = ScoreResultMessages.ToScoreResult(ScoreResultMessages.ToMessage(result));

        Assert.Equal(group, roundTripped.DisplayFigures.Group);
    }

    [Theory]
    [InlineData(CheckOutcome.Pass)]
    [InlineData(CheckOutcome.Fail)]
    [InlineData(CheckOutcome.NotAvailable)]
    public void ToScoreResult_WhenGivenEachOutcome_KeepsIt(CheckOutcome outcome) {
        ScoreResult result = FullResult() with { Checks = [new CoreCheckResult(4, "Avg net cash flow", 1m, "> 0", outcome)] };

        ScoreResult roundTripped = ScoreResultMessages.ToScoreResult(ScoreResultMessages.ToMessage(result));

        Assert.Equal(outcome, roundTripped.Checks[0].Outcome);
    }

    [Fact]
    public void ToMessage_WhenAFigureHasMoreThanNineDecimals_KeepsNine() {
        ScoreResult result = FullResult() with { PriceToBook = 1.0123456789m };

        ScoreResultMsg message = ScoreResultMessages.ToMessage(result);

        Assert.Equal(1.012345678m, (decimal)message.PriceToBook);
    }

    [Fact]
    public void ToScoreResult_WhenTheScorecardIsUnspecified_Throws() {
        ScoreResultMsg message = ScoreResultMessages.ToMessage(FullResult());
        message.Scorecard = ScorecardMsg.Unspecified;

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ScoreResultMessages.ToScoreResult(message));
    }

    [Fact]
    public void ToScoreResult_WhenAnOutcomeIsUnspecified_Throws() {
        ScoreResultMsg message = ScoreResultMessages.ToMessage(FullResult());
        message.Checks[0].Outcome = CheckOutcomeMsg.Unspecified;

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ScoreResultMessages.ToScoreResult(message));
    }

    [Fact]
    public void ToScoreResult_WhenTheGroupIsUnspecified_Throws() {
        ScoreResultMsg message = ScoreResultMessages.ToMessage(FullResult());
        message.DisplayFigures.Group = FinancialGroupMsg.Unspecified;

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ScoreResultMessages.ToScoreResult(message));
    }

    [Fact]
    public void ToScoreResult_WhenADateIsNotIso_Throws() {
        ScoreResultMsg message = ScoreResultMessages.ToMessage(FullResult());
        message.DisplayFigures.Years[0].YearEnd = "31/12/2025";

        _ = Assert.Throws<FormatException>(() => ScoreResultMessages.ToScoreResult(message));
    }

    [Fact]
    public void ToScoreResult_WhenARequiredAmountIsUnset_Throws() {
        ScoreResultMsg message = ScoreResultMessages.ToMessage(FullResult());
        message.DisplayFigures.Goodwill = null;

        _ = Assert.Throws<FormatException>(() => ScoreResultMessages.ToScoreResult(message));
    }

    [Fact]
    public void ToScoreResult_WhenTheDisplayFiguresAreUnset_Throws() {
        ScoreResultMsg message = ScoreResultMessages.ToMessage(FullResult());
        message.DisplayFigures = null;

        _ = Assert.Throws<FormatException>(() => ScoreResultMessages.ToScoreResult(message));
    }

    [Fact]
    public void ToScoreResult_WhenAnRoeIsUnset_Throws() {
        ScoreResultMsg message = ScoreResultMessages.ToMessage(FullResult());
        message.DisplayFigures.RoeCashFlow = null;

        _ = Assert.Throws<FormatException>(() => ScoreResultMessages.ToScoreResult(message));
    }

    [Fact]
    public void ToScoreResult_WhenAnFxRateIsUnset_Throws() {
        ScoreResultMsg message = ScoreResultMessages.ToMessage(FullResult());
        message.ReportingToPriceUsed.Rate = null;

        _ = Assert.Throws<FormatException>(() => ScoreResultMessages.ToScoreResult(message));
    }
}
