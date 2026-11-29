using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using dbm_persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using tsx_aggregator.models;
using tsx_aggregator.Services;
using tsx_aggregator.shared;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// The request processor fills each company's price from the quote service (Shared Scoring LLD 14.1, T7b1), so it can
/// score with it: the list drops a company without a quote, the details keep it at price 0, and a quote service that
/// refuses the request or answers with the wrong type fails the reply with the texts the API has always returned.
/// </summary>
public sealed class StocksDataRequestsProcessorPriceTests : IAsyncLifetime {
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private const string Tsx = Constants.TsxExchange;
    private const string MinimalReport =
        "{\"CurNumShares\":100,\"CurTotalShareholdersEquity\":10,\"CurGoodwill\":0,\"CurIntangibles\":0,\"CurLongTermDebt\":0," +
        "\"CurDividendsPaid\":0,\"CurAdjustedRetainedEarnings\":0,\"OldestRetainedEarnings\":0,\"CurBookValue\":10," +
        "\"AverageNetCashFlow\":0,\"AverageOwnerEarnings\":0}";

    private readonly Mock<IDbmService> _dbm = new(MockBehavior.Strict);
    private readonly Mock<IQuoteService> _quotes = new(MockBehavior.Strict);
    private readonly List<IReadOnlyList<string>> _quoteRequests = [];
    private StocksDataRequestsProcessor? _processor;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() {
        if (_processor is not null) {
            await _processor.StopAsync(CancellationToken.None);
            _processor.Dispose();
        }
    }

    private async Task<StocksDataRequestsProcessor> StartProcessor() {
        var services = new ServiceCollection();
        _ = services.AddSingleton<ILogger<StocksDataRequestsProcessor>>(new NullLogger<StocksDataRequestsProcessor>());
        _ = services.AddSingleton(_dbm.Object);
        _ = services.AddSingleton(_quotes.Object);
        _ = services.AddSingleton(Options.Create(new ScoringOptions()));
        _processor = new StocksDataRequestsProcessor(services.BuildServiceProvider());
        await _processor.StartAsync(CancellationToken.None);
        return _processor;
    }

    private void QuotesReply(object? prices) =>
        _quotes.Setup(q => q.PostRequest(It.IsAny<QuoteServiceInputBase>()))
            .Callback<QuoteServiceInputBase>(req => {
                _quoteRequests.Add([.. ((QuoteServiceFillPricesForSymbolsInput)req).Symbols]);
                _ = req.Completed.TrySetResult(prices);
            })
            .Returns(true);

    private void QuotesRefuse() => _quotes.Setup(q => q.PostRequest(It.IsAny<QuoteServiceInputBase>())).Returns(false);

    private static ProcessedFullInstrumentReportDto Dto(string instrumentSymbol) => new(
        InstrumentId: 1, CompanySymbol: instrumentSymbol.Split('.')[0], CompanyName: instrumentSymbol + " Corp",
        InstrumentSymbol: instrumentSymbol, InstrumentName: instrumentSymbol + " Shares", SerializedReport: MinimalReport,
        InstrumentCreatedDate: new DateTimeOffset(2023, 4, 2, 0, 0, 0, TimeSpan.Zero), InstrumentObsoletedDate: null,
        ReportCreatedDate: new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), ReportObsoletedDate: null,
        NumAnnualCashFlowReports: 3, MostRecentAnnualReportDate: null, MostRecentQuarterlyReportDate: null, LastUpdatedDate: null);

    private void SetupStocks(params string[] instrumentSymbols) {
        var dtos = new List<ProcessedFullInstrumentReportDto>();
        foreach (string symbol in instrumentSymbols)
            dtos.Add(Dto(symbol));
        _ = _dbm.Setup(d => d.GetProcessedStockDataByExchange(Tsx, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<ProcessedFullInstrumentReportDto>>.SetSuccess(dtos));
    }

    private void SetupDetail(ProcessedFullInstrumentReportDto? dto) =>
        _dbm.Setup(d => d.GetProcessedStockDataByExchangeAndSymbol(Tsx, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<ProcessedFullInstrumentReportDto>.SetSuccess(dto!));

    private async Task<GetStocksDataReply> RequestStocks() {
        StocksDataRequestsProcessor processor = await StartProcessor();
        using var req = new GetStocksForExchangeRequest(1, Tsx, null);
        Assert.True(processor.PostRequest(req));
        return Assert.IsType<GetStocksDataReply>(await req.Completed.Task.WaitAsync(Deadline));
    }

    private async Task<GetStocksDetailReply> RequestDetail(string instrumentSymbol) {
        StocksDataRequestsProcessor processor = await StartProcessor();
        using var req = new GetStockDetailsForExchangeRequest(1, Tsx, instrumentSymbol, null);
        Assert.True(processor.PostRequest(req));
        return Assert.IsType<GetStocksDetailReply>(await req.Completed.Task.WaitAsync(Deadline));
    }

    // ---- The list ----

    [Fact]
    public async Task StocksRequest_WhenSomeCompaniesHaveNoQuote_FillsThePricesAndDropsTheRest() {
        SetupStocks("NMR.UN", "CSH", "BLQ", "XTR");
        QuotesReply(new Dictionary<string, decimal> { ["NMR.UN"] = 18.42M, ["BLQ"] = 0.035M, ["XTR"] = 121.5M });

        GetStocksDataReply reply = await RequestStocks();

        Assert.True(reply.Success);
        var priced = new List<string>();
        foreach (GetStocksDataReplyItem item in reply.StocksData)
            priced.Add(item.InstrumentSymbol + "=" + ((decimal)item.PerSharePrice).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(["NMR.UN=18.42", "BLQ=0.035", "XTR=121.5"], priced);
        Assert.Equal(["NMR.UN", "CSH", "BLQ", "XTR"], Assert.Single(_quoteRequests));
    }

    [Fact]
    public async Task StocksRequest_WhenTheQuoteServiceRefusesTheRequest_RepliesWithAFailure() {
        SetupStocks("NMR.UN");
        QuotesRefuse();

        GetStocksDataReply reply = await RequestStocks();

        Assert.False(reply.Success);
        Assert.Equal("Failed to post request to quotes service", reply.ErrorMessage);
        Assert.Empty(reply.StocksData);
    }

    [Fact]
    public async Task StocksRequest_WhenTheQuoteReplyIsTheWrongType_RepliesWithAFailure() {
        SetupStocks("NMR.UN");
        QuotesReply(new List<decimal> { 18.42M });

        GetStocksDataReply reply = await RequestStocks();

        Assert.False(reply.Success);
        Assert.Equal("Got an invalid repsonse from quotes service", reply.ErrorMessage);
        Assert.Empty(reply.StocksData);
    }

    [Fact]
    public async Task StocksRequest_WhenTheDbFails_DoesNotAskForQuotes() {
        _ = _dbm.Setup(d => d.GetProcessedStockDataByExchange(Tsx, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<ProcessedFullInstrumentReportDto>>.SetFailure("connection refused"));

        GetStocksDataReply reply = await RequestStocks();

        Assert.False(reply.Success);
        Assert.Equal("connection refused", reply.ErrorMessage);
        _quotes.Verify(q => q.PostRequest(It.IsAny<QuoteServiceInputBase>()), Times.Never);
    }

    [Fact]
    public async Task StocksRequest_WhenThereAreNoCompanies_DoesNotAskForQuotes() {
        SetupStocks();

        GetStocksDataReply reply = await RequestStocks();

        Assert.True(reply.Success);
        Assert.Empty(reply.StocksData);
        _quotes.Verify(q => q.PostRequest(It.IsAny<QuoteServiceInputBase>()), Times.Never);
    }

    // ---- The details ----

    [Fact]
    public async Task DetailsRequest_WhenQuoted_FillsThePrice() {
        SetupDetail(Dto("NMR.UN"));
        QuotesReply(new Dictionary<string, decimal> { ["NMR.UN"] = 18.42M });

        GetStocksDetailReply reply = await RequestDetail("NMR.UN");

        Assert.True(reply.Success);
        Assert.Equal(18.42M, (decimal)reply.StockDetail.PerSharePrice);
        Assert.Equal(["NMR.UN"], Assert.Single(_quoteRequests));
    }

    [Fact]
    public async Task DetailsRequest_WhenNotQuoted_KeepsTheCompanyAtPriceZero() {
        SetupDetail(Dto("CSH"));
        QuotesReply(new Dictionary<string, decimal>());

        GetStocksDetailReply reply = await RequestDetail("CSH");

        Assert.True(reply.Success);
        Assert.Equal("CSH", reply.StockDetail.InstrumentSymbol);
        Assert.Equal(0M, (decimal)reply.StockDetail.PerSharePrice);
    }

    [Fact]
    public async Task DetailsRequest_WhenNotFound_DoesNotAskForAQuote() {
        SetupDetail(null);

        GetStocksDetailReply reply = await RequestDetail("NOPE");

        Assert.False(reply.Success);
        Assert.Equal("No data found", reply.ErrorMessage);
        _quotes.Verify(q => q.PostRequest(It.IsAny<QuoteServiceInputBase>()), Times.Never);
    }

    [Fact]
    public async Task DetailsRequest_WhenTheQuoteServiceRefusesTheRequest_RepliesWithAFailure() {
        SetupDetail(Dto("NMR.UN"));
        QuotesRefuse();

        GetStocksDetailReply reply = await RequestDetail("NMR.UN");

        Assert.False(reply.Success);
        Assert.Equal("Failed to post request to quotes service", reply.ErrorMessage);
        Assert.Null(reply.StockDetail);
    }

    [Fact]
    public async Task DetailsRequest_WhenTheQuoteReplyIsTheWrongType_RepliesWithAFailure() {
        SetupDetail(Dto("NMR.UN"));
        QuotesReply("18.42");

        GetStocksDetailReply reply = await RequestDetail("NMR.UN");

        Assert.False(reply.Success);
        Assert.Equal("Got an invalid repsonse from quotes service", reply.ErrorMessage);
        Assert.Null(reply.StockDetail);
    }
}
