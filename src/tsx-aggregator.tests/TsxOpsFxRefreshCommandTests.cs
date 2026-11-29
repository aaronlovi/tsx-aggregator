using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Moq;
using tsx_aggregator.Services;
using tsx_ops;
using tsx_ops.Commands;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>tsx-ops fx-refresh: FX rates into scoring_shared.fx_rates through AdminService (Shared Scoring LLD 14.1, T3c).</summary>
public class TsxOpsFxRefreshCommandTests {
    private readonly Mock<AdminService.AdminServiceClient> _client = new();
    private readonly StringWriter _output = new();
    private readonly List<RefreshFxRatesRequest> _requests = [];
    private RefreshFxRatesReply _reply = Reply(success: true, executed: false);

    public TsxOpsFxRefreshCommandTests() {
        _ = _client.Setup(c => c.RefreshFxRatesAsync(It.IsAny<RefreshFxRatesRequest>(), null, It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .Returns((RefreshFxRatesRequest r, Metadata _, DateTime? _, CancellationToken _) => {
                _requests.Add(r);
                return new AsyncUnaryCall<RefreshFxRatesReply>(Task.FromResult(_reply.Clone()), Task.FromResult(new Metadata()),
                    () => Status.DefaultSuccess, () => [], () => { });
            });
    }

    private static RefreshFxRatesReply Reply(bool success, bool executed) {
        var reply = new RefreshFxRatesReply {
            Success = success, Executed = executed, StartDate = "2021-09-01", EndDate = "2026-11-29",
            RowsFetched = 2600, RowsStored = executed ? 2590 : 0, ErrorMessage = success ? "" : "no rates for KRW (boc: down; frankfurter-ecb: down)",
        };
        reply.Currencies.Add(new FxCurrencyRefreshResult { Currency = "USD", Source = "boc", RowsFetched = 1300, RowsStored = executed ? 1295 : 0 });
        reply.Currencies.Add(new FxCurrencyRefreshResult { Currency = "GBP", Source = "frankfurter-ecb", RowsFetched = 1300, RowsStored = executed ? 1295 : 0 });
        if (!success)
            reply.Currencies.Add(new FxCurrencyRefreshResult { Currency = "KRW", Failure = "boc: down; frankfurter-ecb: down" });
        return reply;
    }

    private async Task<int> Run(params string[] args) {
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        using OpsContext context = OpsContext.CreateForTests(config, _output);
        return await new FxRefreshCommand(_ => _client.Object).RunAsync(args, context, CancellationToken.None);
    }

    [Fact]
    public async Task RunAsync_WhenGivenNoArguments_DryRunsTheWholeBackfill() {
        Assert.Equal(ExitCodes.Ok, await Run());

        RefreshFxRatesRequest request = Assert.Single(_requests);
        Assert.Equal(string.Empty, request.StartDate);
        Assert.Equal(string.Empty, request.EndDate);
        Assert.Empty(request.Currencies);
        Assert.False(request.Execute);
        string output = _output.ToString();
        foreach (string expected in new[] { "Dry run", "2021-09-01", "2026-11-29", "--execute", "USD", "boc", "1300", "frankfurter-ecb" })
            Assert.Contains(expected, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WhenGivenOptionsAndExecute_SendsThemAndReportsWhatWasStored() {
        _reply = Reply(success: true, executed: true);

        Assert.Equal(ExitCodes.Ok, await Run("--from", "2026-11-01", "--to", "2026-11-13", "--currencies", "usd,gbp", "--execute"));

        RefreshFxRatesRequest request = Assert.Single(_requests);
        Assert.Equal("2026-11-01", request.StartDate);
        Assert.Equal("2026-11-13", request.EndDate);
        Assert.True(request.Execute);
        Assert.Equal(new[] { "USD", "GBP" }, request.Currencies);
        string output = _output.ToString();
        Assert.DoesNotContain("Dry run", output, StringComparison.Ordinal);
        Assert.Contains("2590", output, StringComparison.Ordinal);
        Assert.Contains("1295", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WhenACurrencyFailed_ListsItAndExitsWithAnError() {
        _reply = Reply(success: false, executed: true);

        Assert.Equal(ExitCodes.Error, await Run("--execute"));

        string output = _output.ToString();
        foreach (string expected in new[] { "KRW", "boc: down", "USD" })
            Assert.Contains(expected, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WhenTheServiceRefusesWithNoCurrencies_PrintsTheError() {
        _reply = new RefreshFxRatesReply { Success = false, ErrorMessage = "start_date 2026-11-10 is after end_date 2026-11-01" };

        Assert.Equal(ExitCodes.Error, await Run("--from", "2026-11-10", "--to", "2026-11-01"));

        Assert.Contains("is after end_date", _output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("--currencies", "")]
    [InlineData("--currencies", "USD,,GBP")]
    public async Task RunAsync_WhenTheArgumentsAreBad_ThrowsAUsageErrorWithoutCalling(params string[] args) {
        _ = await Assert.ThrowsAsync<UsageException>(() => Run(args));
        Assert.Empty(_requests);
    }
}
