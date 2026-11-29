using System;
using System.Threading;
using System.Threading.Tasks;
using dbm_persistence;
using Grpc.Core;
using InnoAndLogic.Scoring.Data.Fx;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using tsx_aggregator.models;
using tsx_aggregator.Services;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>AdminService's RefreshFxRates, behind tsx-ops fx-refresh (Shared Scoring LLD 14.1, T3c).</summary>
public class FxRefreshAdminTests {
    private sealed class TestServerCallContext : ServerCallContext {
        protected override string MethodCore => "test";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "test";
        protected override DateTime DeadlineCore => DateTime.MaxValue;
        protected override Metadata RequestHeadersCore => [];
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore => [];
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => new(null, []);
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotSupportedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }

    private readonly FakeFxFetcher _boc = new(FxSources.BankOfCanada, bothEnds: true);
    private readonly FakeFxFetcher _frankfurter = new(FxSources.Frankfurter, bothEnds: true);
    private readonly FakeFxStore _store = new();

    private AdminSvc Service(bool withRefresher) =>
        new([], Options.Create(new HostedServicesOptions()), new Mock<IDbmService>(MockBehavior.Strict).Object, NullLogger<AdminSvc>.Instance,
            fxRefresher: withRefresher ? new FxRateRefresher(_boc, _frankfurter, _store) : null,
            time: new FixedTimeProvider(new DateTimeOffset(2026, 11, 29, 23, 30, 0, TimeSpan.Zero)));

    private Task<RefreshFxRatesReply> Refresh(RefreshFxRatesRequest request, bool withRefresher = true) =>
        Service(withRefresher).RefreshFxRates(request, new TestServerCallContext());

    [Fact]
    public async Task RefreshFxRates_WhenGivenNoOptions_DryRunsTheBackfillStartToTodayUtcForEveryDefaultCurrency() {
        RefreshFxRatesReply reply = await Refresh(new RefreshFxRatesRequest());

        Assert.True(reply.Success, reply.ErrorMessage);
        Assert.False(reply.Executed);
        Assert.Equal("2021-09-01", reply.StartDate);
        Assert.Equal("2026-11-29", reply.EndDate);
        Assert.Equal(FxRateRefresher.DefaultCurrencies.Count, _boc.Calls.Count);
        for (int i = 0; i < _boc.Calls.Count; i++) {
            Assert.Equal(new[] { FxRateRefresher.DefaultCurrencies[i] }, _boc.Calls[i].Currencies);
            Assert.Equal(new DateOnly(2021, 9, 1), _boc.Calls[i].Start);
            Assert.Equal(new DateOnly(2026, 11, 29), _boc.Calls[i].End);
        }
        Assert.Empty(_store.Stored); // a dry run stores nothing
        Assert.Equal(8, reply.Currencies.Count);
        Assert.All(reply.Currencies, c => Assert.True(c.Source == "boc" && c.RowsFetched == 2 && c.RowsStored == 0));
        Assert.Equal(16, reply.RowsFetched);
    }

    [Fact]
    public async Task RefreshFxRates_WhenExecutedForARangeAndCurrencies_StoresTheirRows() {
        RefreshFxRatesReply reply = await Refresh(new RefreshFxRatesRequest {
            StartDate = "2026-11-01", EndDate = "2026-11-13", Currencies = { "usd", "GBP", "USD" }, Execute = true,
        });

        Assert.True(reply.Success, reply.ErrorMessage);
        Assert.True(reply.Executed);
        Assert.Equal(2, _boc.Calls.Count);
        Assert.Equal(new[] { "USD" }, _boc.Calls[0].Currencies);
        Assert.Equal(new[] { "GBP" }, _boc.Calls[1].Currencies);
        Assert.Equal(4, _store.Stored.Count);
        Assert.Equal("USD", reply.Currencies[0].Currency);
        Assert.Equal(2, reply.Currencies[0].RowsStored);
        Assert.Equal("GBP", reply.Currencies[1].Currency);
        Assert.Equal(2, reply.Currencies[1].RowsStored);
        Assert.Equal(4, reply.RowsStored);
    }

    [Fact]
    public async Task RefreshFxRates_WhenBothSourcesFailForACurrency_ReportsItAndStoresTheRest() {
        _ = _boc.Failing.Add("GBP");
        _ = _frankfurter.Failing.Add("GBP");

        RefreshFxRatesReply reply = await Refresh(new RefreshFxRatesRequest { Currencies = { "USD", "GBP" }, Execute = true });

        Assert.False(reply.Success);
        Assert.Contains("GBP", reply.ErrorMessage, StringComparison.Ordinal);
        Assert.True(reply.Executed);
        FxCurrencyRefreshResult gbp = Assert.Single(reply.Currencies, c => c.Currency == "GBP");
        Assert.Equal(string.Empty, gbp.Source);
        Assert.Equal(0, gbp.RowsFetched);
        Assert.NotEmpty(gbp.Failure);
        Assert.Equal(2, _store.Stored.Count);
        Assert.All(_store.Stored, r => Assert.Equal("USD", r.BaseCurrency));
    }

    [Theory]
    [InlineData("2026-13-01", "", "start_date")]
    [InlineData("", "29/11/2026", "end_date")]
    [InlineData("2026-11-10", "2026-11-01", "after")]
    [InlineData("", "2026-11-30", "future")]
    public async Task RefreshFxRates_WhenTheDatesAreBad_RefusesBeforeAnyFetch(string start, string end, string expected) {
        RefreshFxRatesReply reply = await Refresh(new RefreshFxRatesRequest { StartDate = start, EndDate = end, Execute = true });

        Assert.False(reply.Success);
        Assert.Contains(expected, reply.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(_boc.Calls);
    }

    [Theory]
    [InlineData("US")]
    [InlineData("CAD")]
    public async Task RefreshFxRates_WhenACurrencyIsBad_RefusesBeforeAnyFetch(string currency) {
        RefreshFxRatesReply reply = await Refresh(new RefreshFxRatesRequest { Currencies = { currency }, Execute = true });

        Assert.False(reply.Success);
        Assert.NotEmpty(reply.ErrorMessage);
        Assert.Empty(_boc.Calls);
    }

    [Fact]
    public async Task RefreshFxRates_WhenThereIsNoDatabase_SaysSo() {
        RefreshFxRatesReply reply = await Refresh(new RefreshFxRatesRequest(), withRefresher: false);

        Assert.False(reply.Success);
        Assert.Contains("database", reply.ErrorMessage, StringComparison.Ordinal);
    }
}
