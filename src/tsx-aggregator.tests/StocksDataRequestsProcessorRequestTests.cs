using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using dbm_persistence;
using FluentAssertions;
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
/// The gRPC request path inside tsx-aggregator (code review R40, part 1): StocksDataRequestsProcessor turns the stored
/// processed reports into GetStocksDataReplyItem (the listing fields, the share count and currency), skips a row whose
/// report does not parse without failing the request, answers the details request (found, not found, DB failure) and
/// the dashboard stats request (counts, raw report counts, the RawCollector and QuoteService next-fetch times).
/// Driven through the running BackgroundService with a mocked IDbmService, as the web API's requests arrive.
/// </summary>
public sealed class StocksDataRequestsProcessorRequestTests : IAsyncLifetime {
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private const string Tsx = Constants.TsxExchange;

    // Deliberately not the defaults, so a mapping that ignored the configuration would show.
    private static readonly ScoringOptions Scoring = new() {
        RoeConsistencyMinYears = 3, RoeConsistencyWindowYears = 6, RoeConsistencyMinUsableYears = 4, MaxPriceTargetReturnPct = 7.5m
    };

    private static readonly DateTimeOffset ReportCreated = new(2026, 11, 20, 9, 15, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AnnualReportDate = new(2025, 12, 31, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset QuarterlyReportDate = new(2026, 9, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LastUpdated = new(2026, 11, 19, 23, 4, 11, TimeSpan.Zero);

    private readonly Mock<IDbmService> _dbm = new(MockBehavior.Strict);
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
        _ = services.AddSingleton(FakeQuoteService.PricingEverySymbol(10M));
        _ = services.AddSingleton(Options.Create(Scoring));
        _processor = new StocksDataRequestsProcessor(services.BuildServiceProvider());
        await _processor.StartAsync(CancellationToken.None);
        return _processor;
    }

    /// <summary>
    /// A processed report as the Aggregator stored it before T11 (JsonSerializer.Serialize of a CompanyReport): a mid-size
    /// company with the old figure fields, which the reply no longer reads, beside the share count.
    /// </summary>
    private static JsonObject FullReportJson() => new() {
        ["CurNumShares"] = 182_400_000,
        ["Symbol"] = "NMR",
        ["Name"] = "Northern Maple Rail Corp",
        ["Exchange"] = Tsx,
        ["CurTotalShareholdersEquity"] = 2_310_500_000.40m,
        ["CurGoodwill"] = 412_000_000m,
        ["CurIntangibles"] = 96_300_000m,
        ["CurLongTermDebt"] = 845_000_000m,
        ["CurShortTermDebt"] = 120_000_000m,
        ["CurDividendsPaid"] = 61_200_000m,
        ["AverageDividendsPaid"] = 40_400_000m,
        ["CurRetainedEarnings"] = 1_085_000_000m,
        ["CurRetainedEarningsEstimated"] = true,
        ["CurAdjustedRetainedEarnings"] = 1_120_000_000m,
        ["OldestRetainedEarnings"] = -40_000_000m,
        ["OldestRetainedEarningsEstimated"] = false,
        ["CurBookValue"] = 1_802_200_000.40m,
        ["AverageNetCashFlow"] = -12_500_000m,
        ["AverageOwnerEarnings"] = 198_000_000m,
        ["LatestOwnerEarnings"] = -7_500_000m,
        ["LatestNetCashFlow"] = 3_200_000m,
        ["NumAnnualProcessedCashFlowReports"] = 6,
        ["RoeCashFlowNumerator"] = 293_500_000m,
        ["RoeCashFlowEquity"] = 10_950_000_000m,
        ["RoeOwnerEarningsNumerator"] = 1_188_000_000m,
        ["RoeOwnerEarningsEquity"] = 10_950_000_000m,
        ["RoeOwnerEarningsByYear"] = new JsonArray(
            new JsonObject { ["YearEnd"] = "2025-12-31", ["Roe"] = 0.142m },
            new JsonObject { ["YearEnd"] = "2024-12-31", ["Roe"] = 0.118m },
            new JsonObject { ["YearEnd"] = "2023-12-31", ["Roe"] = null },
            new JsonObject { ["YearEnd"] = "2022-12-31", ["Roe"] = -0.031m },
            new JsonObject { ["YearEnd"] = "2021-12-31", ["Roe"] = 0.105m }),
    };

    private static ProcessedFullInstrumentReportDto Dto(string symbol, string serializedReport) => new(
        InstrumentId: 4021,
        CompanySymbol: symbol,
        CompanyName: symbol + " Holdings Inc.",
        InstrumentSymbol: symbol + ".UN",
        InstrumentName: symbol + " Holdings Trust Units",
        SerializedReport: serializedReport,
        InstrumentCreatedDate: new DateTimeOffset(2023, 4, 2, 0, 0, 0, TimeSpan.Zero),
        InstrumentObsoletedDate: null,
        ReportCreatedDate: ReportCreated,
        ReportObsoletedDate: null,
        NumAnnualCashFlowReports: 6,
        MostRecentAnnualReportDate: AnnualReportDate,
        MostRecentQuarterlyReportDate: QuarterlyReportDate,
        LastUpdatedDate: LastUpdated);

    private void SetupStocks(params ProcessedFullInstrumentReportDto[] dtos) =>
        _dbm.Setup(d => d.GetProcessedStockDataByExchange(Tsx, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<ProcessedFullInstrumentReportDto>>.SetSuccess(dtos));

    private async Task<GetStocksDataReply> RequestStocks() {
        StocksDataRequestsProcessor processor = await StartProcessor();
        using var req = new GetStocksForExchangeRequest(1, Tsx, null);
        processor.PostRequest(req).Should().BeTrue();
        object? reply = await req.Completed.Task.WaitAsync(Deadline);
        return reply.Should().BeOfType<GetStocksDataReply>().Subject;
    }

    private async Task<GetStocksDataReplyItem> RequestSingleItem(JsonObject json) {
        SetupStocks(Dto("NMR", json.ToJsonString()));
        GetStocksDataReply reply = await RequestStocks();
        reply.Success.Should().BeTrue();
        return reply.StocksData.Should().ContainSingle().Subject;
    }

    private async Task<GetStocksDetailReply> RequestDetail(string instrumentSymbol) {
        StocksDataRequestsProcessor processor = await StartProcessor();
        using var req = new GetStockDetailsForExchangeRequest(1, Tsx, instrumentSymbol, null);
        processor.PostRequest(req).Should().BeTrue();
        object? reply = await req.Completed.Task.WaitAsync(Deadline);
        return reply.Should().BeOfType<GetStocksDetailReply>().Subject;
    }

    private async Task<GetDashboardStatsReply> RequestDashboardStats() {
        StocksDataRequestsProcessor processor = await StartProcessor();
        using var req = new GetDashboardStatsRequestInput(1, null);
        processor.PostRequest(req).Should().BeTrue();
        object? reply = await req.Completed.Task.WaitAsync(Deadline);
        return reply.Should().BeOfType<GetDashboardStatsReply>().Subject;
    }

    // ---- GetStocksData: the reply item mapping ----

    [Fact]
    public async Task StocksRequest_WhenGivenAFullReport_MapsTheListingFieldsAndSettings() {
        GetStocksDataReplyItem item = await RequestSingleItem(FullReportJson());

        Assert.Equal(Tsx, item.Exchange);
        Assert.Equal("NMR", item.CompanySymbol);
        Assert.Equal("NMR.UN", item.InstrumentSymbol);
        Assert.Equal("NMR Holdings Inc.", item.CompanyName);
        Assert.Equal("NMR Holdings Trust Units", item.InstrumentName);
        Assert.Equal(ReportCreated, item.CreatedDate.ToDateTimeOffset());
        Assert.Equal(AnnualReportDate, item.MostRecentAnnualReportDate.ToDateTimeOffset());
        Assert.Equal(QuarterlyReportDate, item.MostRecentQuarterlyReportDate.ToDateTimeOffset());
        Assert.Equal(LastUpdated, item.LastUpdatedDate.ToDateTimeOffset());
        Assert.Equal(6, item.NumAnnualProcessedCashFlowReports);
        Assert.Equal(182_400_000, item.CurrentNumShares);
        Assert.Equal(string.Empty, item.ReportingCurrency); // the report has no currency tag

        Assert.Equal(3, item.RoeConsistencyMinYears);
        Assert.Equal(6, item.RoeConsistencyWindowYears);
        Assert.Equal(4, item.RoeConsistencyMinUsableYears);
        Assert.Equal(7.5m, (decimal)item.MaxPriceTargetReturnPct);

        // Filled in later from the quote service.
        Assert.Equal(10m, (decimal)item.PerSharePrice); // FakeQuoteService's price
        // Stored without the core's figures: rebuilding until the requeue (T8a)
        Assert.Equal(ScoringState.Rebuilding, item.ScoringState);
    }

    [Fact]
    public async Task StocksRequest_WhenTheReportIsInUsd_SendsItsCurrency() {
        JsonObject json = FullReportJson();
        json["ReportingCurrency"] = "USD";

        GetStocksDataReplyItem item = await RequestSingleItem(json);

        Assert.Equal("USD", item.ReportingCurrency);
    }

    [Fact]
    public async Task StocksRequest_WhenTheCurrencyIsOverridden_SendsTheOverride() {
        // HMMC's sheets say CAD; it reports in USD (reporting_currency_overrides, read with the report)
        JsonObject json = FullReportJson();
        json["ReportingCurrency"] = "CAD";
        SetupStocks(Dto("HMMC", json.ToJsonString()) with { InstrumentSymbol = "HMMC", ReportingCurrencyOverride = "USD" });
        GetStocksDataReplyItem item = Assert.Single((await RequestStocks()).StocksData);

        Assert.Equal("USD", item.ReportingCurrency);
    }

    [Fact]
    public async Task StocksRequest_MissingReportDates_LeavesThemUnset() {
        ProcessedFullInstrumentReportDto dto = Dto("NMR", FullReportJson().ToJsonString()) with {
            MostRecentAnnualReportDate = null, MostRecentQuarterlyReportDate = null, LastUpdatedDate = null
        };
        SetupStocks(dto);

        GetStocksDataReply reply = await RequestStocks();

        GetStocksDataReplyItem item = reply.StocksData.Should().ContainSingle().Subject;
        item.MostRecentAnnualReportDate.Should().BeNull();
        item.MostRecentQuarterlyReportDate.Should().BeNull();
        item.LastUpdatedDate.Should().BeNull();
        item.CreatedDate.ToDateTimeOffset().Should().Be(ReportCreated);
    }

    [Fact]
    public async Task StocksRequest_WhenGivenASerializedCompanyReport_ServesItsShareCount() {
        // The real Aggregator format, not a hand-written one: guards the mapping against CompanyReport renames.
        var report = new CompanyReport("NMR", "Northern Maple Rail Corp", Tsx, curNumShares: 182_400_000);
        report.ProcessReports(new List<string>());
        SetupStocks(Dto("NMR", JsonSerializer.Serialize(report)));

        GetStocksDataReply reply = await RequestStocks();

        GetStocksDataReplyItem item = Assert.Single(reply.StocksData);
        Assert.Equal(182_400_000, item.CurrentNumShares);
    }

    [Fact]
    public async Task StocksRequest_RowsWhoseReportDoesNotParse_AreSkippedAndTheRestServed() {
        JsonObject missingShareCount = FullReportJson();
        _ = missingShareCount.Remove("CurNumShares");
        JsonObject tooBig = FullReportJson();
        tooBig["CurNumShares"] = decimal.MaxValue;
        SetupStocks(
            Dto("AAA", FullReportJson().ToJsonString()),
            Dto("BAD", "{ \"CurNumShares\": 1000, "),                                 // truncated JSON: TryParse throws
            Dto("MISS", missingShareCount.ToJsonString()),                             // TryParse returns false
            Dto("HUGE", tooBig.ToJsonString()),                                         // TryParse throws: overflows a long
            Dto("ZZZ", FullReportJson().ToJsonString()));

        GetStocksDataReply reply = await RequestStocks();

        reply.Success.Should().BeTrue();
        reply.StocksData.Select(i => i.CompanySymbol).Should().Equal("AAA", "ZZZ");
    }

    [Fact]
    public async Task StocksRequest_DbFailure_RepliesWithTheError() {
        _ = _dbm.Setup(d => d.GetProcessedStockDataByExchange(Tsx, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<ProcessedFullInstrumentReportDto>>.SetFailure("connection refused"));

        GetStocksDataReply reply = await RequestStocks();

        reply.Success.Should().BeFalse();
        reply.ErrorMessage.Should().Be("connection refused");
        reply.StocksData.Should().BeEmpty();
    }

    // ---- GetStocksDetail ----

    [Fact]
    public async Task DetailsRequest_Found_RepliesWithTheSameItemAsTheList() {
        ProcessedFullInstrumentReportDto dto = Dto("NMR", FullReportJson().ToJsonString());
        _ = _dbm.Setup(d => d.GetProcessedStockDataByExchangeAndSymbol(Tsx, "NMR.UN", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<ProcessedFullInstrumentReportDto>.SetSuccess(dto));
        SetupStocks(dto);

        GetStocksDetailReply detail = await RequestDetail("NMR.UN");

        detail.Success.Should().BeTrue();
        detail.ErrorMessage.Should().BeEmpty();
        detail.StockDetail.Should().NotBeNull();
        detail.StockDetail.InstrumentSymbol.Should().Be("NMR.UN");
        detail.StockDetail.CurrentNumShares.Should().Be(182_400_000);

        // One mapping for both requests.
        using var listReq = new GetStocksForExchangeRequest(2, Tsx, null);
        _processor!.PostRequest(listReq).Should().BeTrue();
        var list = (GetStocksDataReply)(await listReq.Completed.Task.WaitAsync(Deadline))!;
        detail.StockDetail.Should().Be(list.StocksData.Single());
    }

    [Fact]
    public async Task DetailsRequest_ReportDoesNotParse_RepliesWithoutADetail() {
        ProcessedFullInstrumentReportDto dto = Dto("NMR", "not json");
        _ = _dbm.Setup(d => d.GetProcessedStockDataByExchangeAndSymbol(Tsx, "NMR.UN", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<ProcessedFullInstrumentReportDto>.SetSuccess(dto));

        GetStocksDetailReply detail = await RequestDetail("NMR.UN");

        detail.StockDetail.Should().BeNull();
    }

    [Fact]
    public async Task DetailsRequest_NotFound_RepliesWithoutADetail() {
        // The DB call succeeds with no row (DbmService returns the statement's null report).
        _ = _dbm.Setup(d => d.GetProcessedStockDataByExchangeAndSymbol(Tsx, "NOPE", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Result<ProcessedFullInstrumentReportDto>(true, string.Empty, null));

        GetStocksDetailReply detail = await RequestDetail("NOPE");

        detail.StockDetail.Should().BeNull();
        // The "No data found" branch was reached only by DB failures (the branches were the wrong way round).
        detail.Success.Should().BeFalse();
        detail.ErrorMessage.Should().Be("No data found");
    }

    [Fact]
    public async Task DetailsRequest_DbFailure_RepliesWithAFailure() {
        _ = _dbm.Setup(d => d.GetProcessedStockDataByExchangeAndSymbol(Tsx, "NMR.UN", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<ProcessedFullInstrumentReportDto>.SetFailure("connection refused"));

        GetStocksDetailReply detail = await RequestDetail("NMR.UN");

        detail.Success.Should().BeFalse();
        detail.ErrorMessage.Should().Be("connection refused", "a DB failure keeps its own error, not \"No data found\"");
        detail.StockDetail.Should().BeNull();
    }

    // ---- GetDashboardStats ----

    private static readonly DateTimeOffset RawIngestion = new(2026, 11, 22, 3, 41, 7, TimeSpan.Zero);
    private static readonly DateTimeOffset Aggregation = new(2026, 11, 22, 3, 52, 30, TimeSpan.Zero);

    private void SetupDashboardStats() =>
        _dbm.Setup(d => d.GetDashboardStats(It.IsAny<CancellationToken>()))
            .ReturnsAsync((Result.SUCCESS, TestDataFactory.CreateDashboardStatsDto(
                totalActiveInstruments: 2_184,
                totalObsoletedInstruments: 317,
                instrumentsWithProcessedReports: 1_902,
                mostRecentRawIngestion: RawIngestion,
                mostRecentAggregation: Aggregation,
                unprocessedEventCount: 14,
                rawReportCountsByType: [new RawReportCountByTypeDto(1, 9_120), new RawReportCountByTypeDto(2, 9_087), new RawReportCountByTypeDto(3, 9_133)])));

    [Fact]
    public async Task DashboardStatsRequest_MapsEveryField() {
        SetupDashboardStats();
        // Saved times are timestamp without time zone, read back with an unspecified kind, and are UTC.
        _ = _dbm.Setup(d => d.GetApplicationCommonState(It.IsAny<CancellationToken>()))
            .ReturnsAsync((Result.SUCCESS, new ApplicationCommonState(false,
                new DateTime(2026, 11, 22, 4, 41, 7, DateTimeKind.Unspecified),
                new DateTime(2026, 11, 22, 3, 45, 0, DateTimeKind.Unspecified),
                new DateTime(2026, 11, 22, 5, 0, 0, DateTimeKind.Unspecified),
                InstrumentKey.Empty)));

        GetDashboardStatsReply reply = await RequestDashboardStats();

        reply.Success.Should().BeTrue();
        reply.TotalActiveInstruments.Should().Be(2_184);
        reply.TotalObsoletedInstruments.Should().Be(317);
        reply.InstrumentsWithProcessedReports.Should().Be(1_902);
        reply.InstrumentsWithoutProcessedReports.Should().Be(282);
        reply.MostRecentRawIngestion.ToDateTimeOffset().Should().Be(RawIngestion);
        reply.MostRecentAggregation.ToDateTimeOffset().Should().Be(Aggregation);
        reply.UnprocessedEventCount.Should().Be(14);
        reply.RawReportCounts.Select(c => (c.ReportType, c.Count)).Should().Equal((1, 9_120L), (2, 9_087L), (3, 9_133L));
        reply.NextFetchDirectoryTime.ToDateTime().Should().Be(new DateTime(2026, 11, 22, 4, 41, 7, DateTimeKind.Utc));
        reply.NextFetchInstrumentDataTime.ToDateTime().Should().Be(new DateTime(2026, 11, 22, 3, 45, 0, DateTimeKind.Utc));
        reply.NextFetchQuotesTime.ToDateTime().Should().Be(new DateTime(2026, 11, 22, 5, 0, 0, DateTimeKind.Utc));
        reply.NextAggregatorCycleTime.Should().BeNull("no Aggregator is running");
    }

    [Fact]
    public async Task DashboardStatsRequest_NoSavedTimesOrDates_LeavesThemUnset() {
        _ = _dbm.Setup(d => d.GetDashboardStats(It.IsAny<CancellationToken>()))
            .ReturnsAsync((Result.SUCCESS, TestDataFactory.CreateDashboardStatsDto(totalActiveInstruments: 5)));
        _ = _dbm.Setup(d => d.GetApplicationCommonState(It.IsAny<CancellationToken>()))
            .ReturnsAsync((Result.SUCCESS, new ApplicationCommonState()));

        GetDashboardStatsReply reply = await RequestDashboardStats();

        reply.Success.Should().BeTrue();
        reply.TotalActiveInstruments.Should().Be(5);
        reply.MostRecentRawIngestion.Should().BeNull();
        reply.MostRecentAggregation.Should().BeNull();
        reply.NextFetchDirectoryTime.Should().BeNull();
        reply.NextFetchInstrumentDataTime.Should().BeNull();
        reply.NextFetchQuotesTime.Should().BeNull();
        reply.RawReportCounts.Should().BeEmpty();
    }

    [Fact]
    public async Task DashboardStatsRequest_AppStateReadFails_StillServesTheStats() {
        SetupDashboardStats();
        _ = _dbm.Setup(d => d.GetApplicationCommonState(It.IsAny<CancellationToken>()))
            .ReturnsAsync((Result.SetFailure("timeout"), (ApplicationCommonState?)null));

        GetDashboardStatsReply reply = await RequestDashboardStats();

        reply.Success.Should().BeTrue();
        reply.TotalActiveInstruments.Should().Be(2_184);
        reply.RawReportCounts.Should().HaveCount(3);
        reply.NextFetchDirectoryTime.Should().BeNull();
        reply.NextFetchInstrumentDataTime.Should().BeNull();
        reply.NextFetchQuotesTime.Should().BeNull();
    }

    [Fact]
    public async Task DashboardStatsRequest_StatsReadFails_RepliesWithTheErrorAndNoFigures() {
        _ = _dbm.Setup(d => d.GetDashboardStats(It.IsAny<CancellationToken>()))
            .ReturnsAsync((Result.SetFailure("relation does not exist"), (DashboardStatsDto?)null));

        GetDashboardStatsReply reply = await RequestDashboardStats();

        reply.Success.Should().BeFalse();
        reply.ErrorMessage.Should().Be("relation does not exist");
        reply.TotalActiveInstruments.Should().Be(0);
        reply.RawReportCounts.Should().BeEmpty();
        _dbm.Verify(d => d.GetApplicationCommonState(It.IsAny<CancellationToken>()), Times.Never);
    }
}
