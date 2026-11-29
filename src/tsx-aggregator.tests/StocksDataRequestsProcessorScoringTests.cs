using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using dbm_persistence;
using InnoAndLogic.Scoring.Data.Fx;
using InnoAndLogic.Scoring.Rules.Aggregation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using tsx_aggregator.models;
using tsx_aggregator.Services;
using tsx_aggregator.shared;
using Xunit;
using FxSnapshotResult = InnoAndLogic.Scoring.Rules.Common.Result<InnoAndLogic.Scoring.Data.Fx.IFxRateSnapshot>;
using ErrorCodes = InnoAndLogic.Scoring.Rules.Common.ErrorCodes;
using MonthEnd = InnoAndLogic.Scoring.Rules.Common.MonthEnd;

namespace tsx_aggregator.tests;

/// <summary>
/// The request processor runs the shared core's Evaluate on each company's stored figures (Shared Scoring LLD 14.1,
/// T7b2): with its price, the month-end rates read once per request, and the reporting-currency override. A report
/// without figures, or with figures of a version the core can't read, is "rebuilding"; a market input the core refuses
/// is "failed". Either way the company is still served.
/// </summary>
public sealed class StocksDataRequestsProcessorScoringTests : IAsyncLifetime {
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private const string Tsx = Constants.TsxExchange;
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 11, 29);
    private static readonly DateOnly RateDate = new(2026, 10, 30);

    private readonly Mock<IDbmService> _dbm = new(MockBehavior.Strict);
    private readonly Mock<IFxRateReader> _fxRates = new(MockBehavior.Strict);
    private readonly List<IReadOnlyList<string>> _rateRequests = [];
    private readonly List<DateOnly> _rateScoringDates = [];
    private StocksDataRequestsProcessor? _processor;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() {
        if (_processor is not null) {
            await _processor.StopAsync(CancellationToken.None);
            _processor.Dispose();
        }
    }

    private async Task<StocksDataRequestsProcessor> StartProcessor(bool withRateReader = true) {
        var services = new ServiceCollection();
        _ = services.AddSingleton<ILogger<StocksDataRequestsProcessor>>(new NullLogger<StocksDataRequestsProcessor>());
        _ = services.AddSingleton(_dbm.Object);
        _ = services.AddSingleton(FakeQuoteService.PricingEverySymbol(10M));
        _ = services.AddSingleton(Options.Create(new ScoringOptions()));
        _ = services.AddSingleton<TimeProvider>(new FixedTimeProvider(Now));
        if (withRateReader)
            _ = services.AddSingleton(_fxRates.Object);
        _processor = new StocksDataRequestsProcessor(services.BuildServiceProvider()) { RateReadRetryDelay = TimeSpan.Zero };
        await _processor.StartAsync(CancellationToken.None);
        return _processor;
    }

    /// <summary>The rate reader answers with one Bank of Canada rate, USD → CAD 1.4 on 2026-10-30.</summary>
    private void RatesReply() =>
        _fxRates.Setup(r => r.LoadForScoringDate(It.IsAny<IReadOnlyList<string>>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<string>, DateOnly, CancellationToken>((currencies, scoringDate, _) => {
                _rateRequests.Add([.. currencies]);
                _rateScoringDates.Add(scoringDate);
            })
            .ReturnsAsync(FxSnapshotResult.Success(FxRateSnapshot.Create(MonthEnd.Target(Today), 7,
                [new FxRateRow(RateDate, "USD", "CAD", 1.4m, FxSources.BankOfCanada)])));

    private static CompanyFigures Figures(string currency) => new() {
        ReportingCurrency = currency,
        LatestBalanceSheetDate = new DateOnly(2026, 9, 30),
        NewestReportDate = new DateOnly(2026, 9, 30),
        HistoryYears = 5,
        Equity = 1_000m,
        BookValue = 1_000m,
    };

    /// <summary>A stored processed report as written before T11 (with the old fields), and the core's figures when given.</summary>
    private static string Report(JsonNode? scoringFigures) {
        var json = new JsonObject {
            ["CurNumShares"] = 100, ["CurTotalShareholdersEquity"] = 1_000m, ["CurGoodwill"] = 0m, ["CurIntangibles"] = 0m,
            ["CurLongTermDebt"] = 0m, ["CurDividendsPaid"] = 0m, ["CurAdjustedRetainedEarnings"] = 0m, ["OldestRetainedEarnings"] = 0m,
            ["CurBookValue"] = 1_000m, ["AverageNetCashFlow"] = 0m, ["AverageOwnerEarnings"] = 0m,
        };
        if (scoringFigures is not null)
            json["ScoringFigures"] = scoringFigures;
        return json.ToJsonString();
    }

    private static string Report(CompanyFigures figures) => Report(JsonSerializer.SerializeToNode(figures));

    private static ProcessedFullInstrumentReportDto Dto(string instrumentSymbol, string serializedReport, string? currencyOverride = null) => new(
        InstrumentId: 1, CompanySymbol: instrumentSymbol.Split('.')[0], CompanyName: instrumentSymbol + " Corp",
        InstrumentSymbol: instrumentSymbol, InstrumentName: instrumentSymbol + " Shares", SerializedReport: serializedReport,
        InstrumentCreatedDate: new DateTimeOffset(2023, 4, 2, 0, 0, 0, TimeSpan.Zero), InstrumentObsoletedDate: null,
        ReportCreatedDate: new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), ReportObsoletedDate: null,
        NumAnnualCashFlowReports: 5, ReportingCurrencyOverride: currencyOverride);

    private void SetupStocks(params ProcessedFullInstrumentReportDto[] dtos) =>
        _dbm.Setup(d => d.GetProcessedStockDataByExchange(Tsx, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<ProcessedFullInstrumentReportDto>>.SetSuccess(dtos));

    private async Task<GetStocksDataReplyItem> RequestSingle(ProcessedFullInstrumentReportDto dto, bool withRateReader = true) {
        SetupStocks(dto);
        GetStocksDataReply reply = await RequestStocks(withRateReader);
        Assert.True(reply.Success);
        return Assert.Single(reply.StocksData);
    }

    private async Task<GetStocksDataReply> RequestStocks(bool withRateReader = true) {
        StocksDataRequestsProcessor processor = await StartProcessor(withRateReader);
        using var req = new GetStocksForExchangeRequest(1, Tsx, null);
        Assert.True(processor.PostRequest(req));
        return Assert.IsType<GetStocksDataReply>(await req.Completed.Task.WaitAsync(Deadline));
    }

    private async Task<GetStocksDetailReply> RequestDetail(ProcessedFullInstrumentReportDto dto) {
        _ = _dbm.Setup(d => d.GetProcessedStockDataByExchangeAndSymbol(Tsx, dto.InstrumentSymbol, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<ProcessedFullInstrumentReportDto>.SetSuccess(dto));
        StocksDataRequestsProcessor processor = await StartProcessor();
        using var req = new GetStockDetailsForExchangeRequest(1, Tsx, dto.InstrumentSymbol, null);
        Assert.True(processor.PostRequest(req));
        return Assert.IsType<GetStocksDetailReply>(await req.Completed.Task.WaitAsync(Deadline));
    }

    // ---- Scored ----

    [Fact]
    public async Task StocksRequest_WhenTheReportHasFigures_ScoresItAtItsPrice() {
        RatesReply();

        GetStocksDataReplyItem item = await RequestSingle(Dto("NMR.UN", Report(Figures("CAD"))));

        Assert.Equal(ScoringState.Scored, item.ScoringState);
        Assert.Equal(ScorecardMsg.Ordinary, item.Score.Scorecard);
        Assert.Equal(16, item.Score.Checks.Count);
        Assert.Equal(1_000m, (decimal)item.Score.MarketCap); // 10 × 100 shares
        Assert.Equal("CAD", item.Score.DisplayCurrency);
        Assert.Null(item.Score.ReportingToPriceUsed);
        Assert.Equal(1.4m, (decimal)item.Score.UsdToPriceUsed.Rate); // the USD floor in CAD
        Assert.False(item.Score.FxMissing);
    }

    [Fact]
    public async Task StocksRequest_WhenAUsdReporterTradesInCad_ConvertsAtTheMonthEndRate() {
        RatesReply();

        GetStocksDataReplyItem item = await RequestSingle(Dto("HMMC", Report(Figures("USD"))));

        Assert.Equal(ScoringState.Scored, item.ScoringState);
        Assert.Equal(1.4m, (decimal)item.Score.ReportingToPriceUsed.Rate);
        Assert.Equal("2026-10-30", item.Score.ReportingToPriceUsed.RateDate);
        Assert.Equal(1_400m, (decimal)item.Score.DisplayFigures.BookValue);
        Assert.Equal("CAD", item.Score.DisplayCurrency);
    }

    [Fact]
    public async Task StocksRequest_WhenThereIsAnOverride_ConvertsFromTheOverride() {
        RatesReply();

        GetStocksDataReplyItem item = await RequestSingle(Dto("HMMC", Report(Figures("CAD")), currencyOverride: "USD"));

        Assert.Equal(1.4m, (decimal)item.Score.ReportingToPriceUsed.Rate);
        Assert.Equal(1_400m, (decimal)item.Score.DisplayFigures.BookValue);
    }

    [Fact]
    public async Task StocksRequest_WhenSeveralCompaniesAreScored_ReadsTheRatesOnceForTheScoringDate() {
        RatesReply();
        SetupStocks(Dto("NMR.UN", Report(Figures("CAD"))), Dto("HMMC", Report(Figures("USD"))), Dto("FFH.U", Report(Figures("USD"))),
            Dto("OLD", Report(scoringFigures: null)));

        GetStocksDataReply reply = await RequestStocks();

        Assert.Equal(4, reply.StocksData.Count);
        Assert.Equal(["CAD", "USD"], new SortedSet<string>(Assert.Single(_rateRequests), StringComparer.Ordinal));
        Assert.Equal(Today, Assert.Single(_rateScoringDates));
    }

    private static readonly FxSnapshotResult ReadFailure = FxSnapshotResult.Failure(ErrorCodes.FxUnavailable, "fx_rates read failed: connection refused");

    private static FxSnapshotResult ReadSuccess() =>
        FxSnapshotResult.Success(FxRateSnapshot.Create(MonthEnd.Target(Today), 7, [new FxRateRow(RateDate, "USD", "CAD", 1.4m, FxSources.BankOfCanada)]));

    private void RatesReplyInTurn(params FxSnapshotResult[] results) {
        var sequence = _fxRates.SetupSequence(r => r.LoadForScoringDate(It.IsAny<IReadOnlyList<string>>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()));
        foreach (FxSnapshotResult result in results)
            sequence = sequence.ReturnsAsync(result);
    }

    private void VerifyRateReads(int times) =>
        _fxRates.Verify(r => r.LoadForScoringDate(It.IsAny<IReadOnlyList<string>>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()),
            Times.Exactly(times));

    [Fact]
    public async Task StocksRequest_WhenTheRateReadFailsOnce_RetriesAndScoresWithTheRates() {
        RatesReplyInTurn(ReadFailure, ReadSuccess());

        GetStocksDataReplyItem item = await RequestSingle(Dto("HMMC", Report(Figures("USD"))));

        Assert.Equal(ScoringState.Scored, item.ScoringState);
        Assert.False(item.Score.FxMissing);
        Assert.Equal(1.4m, (decimal)item.Score.ReportingToPriceUsed.Rate);
        VerifyRateReads(2);
    }

    [Fact]
    public async Task StocksRequest_WhenTheRateReadFailsTwice_RepliesWithAFailureRatherThanScoresWithoutRates() {
        // A database hiccup would otherwise mark check 2 N/A for every company, and the alert would report false drops.
        RatesReplyInTurn(ReadFailure, ReadFailure);
        SetupStocks(Dto("NMR.UN", Report(Figures("CAD"))), Dto("HMMC", Report(Figures("USD"))));

        GetStocksDataReply reply = await RequestStocks();

        Assert.False(reply.Success);
        Assert.Equal("FX rates unavailable: fx_rates read failed: connection refused", reply.ErrorMessage);
        Assert.Empty(reply.StocksData);
        VerifyRateReads(2);
    }

    [Fact]
    public async Task DetailsRequest_WhenTheRateReadFailsTwice_RepliesWithAFailure() {
        RatesReplyInTurn(ReadFailure, ReadFailure);

        GetStocksDetailReply reply = await RequestDetail(Dto("HMMC", Report(Figures("USD"))));

        Assert.False(reply.Success);
        Assert.Equal("FX rates unavailable: fx_rates read failed: connection refused", reply.ErrorMessage);
        Assert.Null(reply.StockDetail);
    }

    [Fact]
    public async Task StocksRequest_WhenThereIsNoRateReader_ScoresWithTheRateMissing() {
        GetStocksDataReplyItem item = await RequestSingle(Dto("HMMC", Report(Figures("USD"))), withRateReader: false);

        Assert.Equal(ScoringState.Scored, item.ScoringState);
        Assert.True(item.Score.FxMissing);
    }

    // ---- Rebuilding and failed ----

    [Fact]
    public async Task StocksRequest_WhenTheReportHasNoFigures_IsRebuildingAndStillServed() {
        GetStocksDataReplyItem item = await RequestSingle(Dto("OLD", Report(scoringFigures: null)));

        Assert.Equal(ScoringState.Rebuilding, item.ScoringState);
        Assert.Null(item.Score);
        Assert.Equal(10m, (decimal)item.PerSharePrice);
        _fxRates.Verify(r => r.LoadForScoringDate(It.IsAny<IReadOnlyList<string>>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task StocksRequest_WhenTheFiguresAreOfAnUnknownVersion_IsRebuilding() {
        RatesReply();

        GetStocksDataReplyItem item = await RequestSingle(Dto("NEW", Report(Figures("CAD") with { Version = CompanyFigures.CurrentVersion + 1 })));

        Assert.Equal(ScoringState.Rebuilding, item.ScoringState);
        Assert.Null(item.Score);
    }

    [Fact]
    public async Task StocksRequest_WhenTheFiguresDoNotParse_IsRebuildingAndStillServed() {
        GetStocksDataReplyItem item = await RequestSingle(Dto("BAD", Report(JsonValue.Create(5))));

        Assert.Equal(ScoringState.Rebuilding, item.ScoringState);
        Assert.Null(item.Score);
    }

    [Fact]
    public async Task StocksRequest_WhenOneCompanysFiguresAreCorrupted_IsRebuildingAndTheOthersAreScored() {
        RatesReply();
        string corrupted = Report(Figures("CAD")).Replace("\"HistoryYears\":5", "\"HistoryYears\":\"five\"", StringComparison.Ordinal);
        Assert.Contains("\"five\"", corrupted, StringComparison.Ordinal);
        SetupStocks(Dto("BAD", corrupted), Dto("NMR.UN", Report(Figures("CAD"))));

        GetStocksDataReply reply = await RequestStocks();

        Assert.True(reply.Success);
        Assert.Equal(2, reply.StocksData.Count);
        var states = new Dictionary<string, ScoringState>(StringComparer.Ordinal);
        foreach (GetStocksDataReplyItem item in reply.StocksData)
            states[item.InstrumentSymbol] = item.ScoringState;
        Assert.Equal(ScoringState.Rebuilding, states["BAD"]);
        Assert.Equal(ScoringState.Scored, states["NMR.UN"]);
    }

    [Fact]
    public async Task StocksRequest_WhenTheCoreRefusesTheMarketInput_IsFailedAndStillServed() {
        RatesReply();

        GetStocksDataReplyItem item = await RequestSingle(Dto("HMMC", Report(Figures("CAD")), currencyOverride: "usd"));

        Assert.Equal(ScoringState.Failed, item.ScoringState);
        Assert.Null(item.Score);
    }

    // ---- The details ----

    [Fact]
    public async Task DetailsRequest_WhenTheReportHasFigures_ScoresIt() {
        RatesReply();

        GetStocksDetailReply reply = await RequestDetail(Dto("HMMC", Report(Figures("USD"))));

        Assert.True(reply.Success);
        Assert.Equal(ScoringState.Scored, reply.StockDetail.ScoringState);
        Assert.Equal(1.4m, (decimal)reply.StockDetail.Score.ReportingToPriceUsed.Rate);
    }

    [Fact]
    public async Task DetailsRequest_WhenTheReportHasNoFigures_IsRebuilding() {
        GetStocksDetailReply reply = await RequestDetail(Dto("OLD", Report(scoringFigures: null)));

        Assert.True(reply.Success);
        Assert.Equal(ScoringState.Rebuilding, reply.StockDetail.ScoringState);
        Assert.Null(reply.StockDetail.Score);
    }
}
