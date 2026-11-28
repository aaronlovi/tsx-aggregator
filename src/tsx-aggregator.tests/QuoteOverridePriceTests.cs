using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using tsx_aggregator.Services;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// The Yahoo price fetched through the web app for a price the quote sheet shows as N/A. On the deploy laptop the web app
/// hung on one ticker (NRR.UN, 2026-11-28) until HttpClient's 100-second timeout, logged as an error without the symbol.
/// </summary>
public sealed class QuoteOverridePriceTests {
    private const string Url = "https://example.invalid/exec?ticker=NRR-UN.TO";
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(100);

    private sealed class RecordingLogger : ILogger {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Enqueue((logLevel, formatter(state, exception)));
    }

    private sealed class StubHandler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(ct);
    }

    /// <summary>A client whose own timeout is long, as HttpClient's default is, so only the method's timeout can end a hang.</summary>
    private static HttpClient Client(Func<CancellationToken, Task<HttpResponseMessage>> respond) =>
        new(new StubHandler(respond)) { Timeout = TimeSpan.FromSeconds(5) };

    private static HttpClient Replying(HttpStatusCode status, string body) =>
        Client(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) }));

    private static async Task<HttpResponseMessage> Hang(CancellationToken ct) {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException("unreachable");
    }

    [Fact]
    public async Task APrice_IsReturned() {
        var logger = new RecordingLogger();
        string? price = await GoogleSheetsService.FetchOverridePriceAsync(
            Replying(HttpStatusCode.OK, "14.58"), Url, "NRR-UN", ShortTimeout, logger, CancellationToken.None);
        _ = price.Should().Be("14.58");
        _ = logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task AHangingRequest_GivesUpAtTheTimeout_WithAWarningNamingTheSymbol() {
        var logger = new RecordingLogger();
        var clock = Stopwatch.StartNew();

        string? price = await GoogleSheetsService.FetchOverridePriceAsync(
            Client(Hang), Url, "NRR-UN", ShortTimeout, logger, CancellationToken.None);

        _ = price.Should().BeNull();
        _ = clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2), "the method's timeout, not the client's");
        _ = logger.Entries.Should().ContainSingle()
            .Which.Should().Match<(LogLevel Level, string Message)>(e =>
                e.Level == LogLevel.Warning && e.Message.Contains("NRR-UN") && e.Message.Contains("timed out"));
    }

    [Fact]
    public async Task ANetworkError_IsAWarningNamingTheSymbol() {
        var logger = new RecordingLogger();
        string? price = await GoogleSheetsService.FetchOverridePriceAsync(
            Client(_ => throw new HttpRequestException("Name or service not known")), Url, "NRR-UN", ShortTimeout, logger, CancellationToken.None);
        _ = price.Should().BeNull();
        _ = logger.Entries.Should().ContainSingle()
            .Which.Should().Match<(LogLevel Level, string Message)>(e => e.Level == LogLevel.Warning && e.Message.Contains("NRR-UN"));
    }

    [Fact]
    public async Task ShuttingDown_IsNotSwallowedAsATimeout() {
        var logger = new RecordingLogger();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        Func<Task> fetch = () => GoogleSheetsService.FetchOverridePriceAsync(
            Client(Hang), Url, "NRR-UN", TimeSpan.FromSeconds(3), logger, cts.Token);
        _ = await fetch.Should().ThrowAsync<OperationCanceledException>();
        _ = logger.Entries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "oops", "Failed to fetch")]
    [InlineData(HttpStatusCode.OK, "#N/A", "Failed to parse")]
    public async Task NoUsablePrice_IsAWarningNamingTheSymbol(HttpStatusCode status, string body, string expected) {
        var logger = new RecordingLogger();
        string? price = await GoogleSheetsService.FetchOverridePriceAsync(
            Replying(status, body), Url, "NRR-UN", ShortTimeout, logger, CancellationToken.None);
        _ = price.Should().BeNull();
        _ = logger.Entries.Should().ContainSingle()
            .Which.Should().Match<(LogLevel Level, string Message)>(e =>
                e.Level == LogLevel.Warning && e.Message.Contains("NRR-UN") && e.Message.Contains(expected));
    }
}
