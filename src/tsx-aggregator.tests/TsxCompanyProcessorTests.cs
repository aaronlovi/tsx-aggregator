using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PuppeteerSharp;
using tsx_aggregator.models;
using tsx_aggregator.shared;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// The company processor's handling of responses, without a browser: responses are fed straight into its loop.
/// Code review P11 (an error ended nothing, so each failed scrape waited the full timeout) and R8 (a retry reset the
/// parser from the caller's thread while late responses from the previous page could still arrive).
/// </summary>
public sealed class TsxCompanyProcessorTests : IAsyncLifetime {
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private const string Url = "https://app.quotemedia.com/datatool/getFinancialsEnhancedBySymbol.json?reportType={0}&symbol=ABC";
    private const string QuoteUrl = "https://app.quotemedia.com/datatool/getEnhancedQuotes.json?symbols=ABC";
    private const string Reports = """{"results":{"Company":{"Report":[{"reportDate":"2025-12-31","CashFlow":{"A":1},"IncomeStatement":{"B":2},"BalanceSheet":{"C":3}}]}}}""";
    private const string QuoteBody = """{"results":{"quote":[{"key":{},"pricedata":{"last":2},"fundamental":{"totalsharesoutstanding":10}}]}}""";

    private readonly CancellationTokenSource _stop = new();
    private TsxCompanyProcessor? _processor;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() {
        await _stop.CancelAsync();
        if (_processor is not null) {
            await _processor.StopAsync(CancellationToken.None);
            _processor.Dispose();
        }
        _stop.Dispose();
    }

    /// <summary>When the test instrument was last scraped: by default it used to scrape, so a failure is an error.</summary>
    private static readonly DateTimeOffset UsedToScrape = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private async Task<TsxCompanyProcessor> Start(ILogger<TsxCompanyProcessor>? logger = null, bool neverScraped = false) {
        var services = new ServiceCollection();
        _ = services.AddSingleton(logger ?? NullLogger<TsxCompanyProcessor>.Instance);
        _ = services.AddSingleton<ILogger<TsxCompanyProcessorFsm>>(NullLogger<TsxCompanyProcessorFsm>.Instance);
        // An installed browser path, so Create does not download one; no browser is launched in these tests.
        _ = services.AddSingleton(Options.Create(new ScraperOptions { BrowserExecutablePath = "/usr/bin/true" }));
        var instrument = new InstrumentDto(1, "TSX", "ABC", "ABC Inc.", "ABC", "ABC Common", DateTimeOffset.UtcNow, null) {
            LastScrapedDate = neverScraped ? null : UsedToScrape,
        };
        _processor = await TsxCompanyProcessor.Create(instrument, services.BuildServiceProvider(), _stop.Token);
        await _processor.StartAsync(_stop.Token);
        return _processor;
    }

    private static GotResponse Financials(int attempt, char type, string body) =>
        new() { Attempt = attempt, Url = string.Format(Url, type), Text = body };

    [Fact]
    public async Task AllResponses_CompleteTheAttemptWithTheData() {
        TsxCompanyProcessor processor = await Start();
        Task<string?> attempt = processor.BeginAttempt(1);

        processor.PostResponse(new GotResponse { Attempt = 1, Url = QuoteUrl, Text = QuoteBody }).Should().BeTrue();
        _ = processor.PostResponse(Financials(1, 'Q', Reports));
        _ = processor.PostResponse(Financials(1, 'A', Reports));

        (await attempt.WaitAsync(Deadline)).Should().BeNull("no error");
        processor.CompanyReport!.PricePerShare.Should().Be(2m);
    }

    [Fact]
    public async Task ErrorInOurResponse_EndsTheAttemptAtOnce() {
        TsxCompanyProcessor processor = await Start();
        Task<string?> attempt = processor.BeginAttempt(1);

        _ = processor.PostResponse(Financials(1, 'Q', """{"results":{"Company":{}}}"""));

        (await attempt.WaitAsync(Deadline)).Should().Contain("Invalid body");
    }

    [Fact]
    public async Task ResponseFromAnEarlierAttempt_IsIgnored() {
        TsxCompanyProcessor processor = await Start();
        _ = processor.BeginAttempt(1);
        Task<string?> second = processor.BeginAttempt(2);

        // A late error from the first page must not end the second attempt...
        _ = processor.PostResponse(Financials(1, 'Q', """{"results":{"Company":{}}}"""));
        // ...and the second attempt's own responses still complete it.
        _ = processor.PostResponse(new GotResponse { Attempt = 2, Url = QuoteUrl, Text = QuoteBody });
        _ = processor.PostResponse(Financials(2, 'Q', Reports));
        _ = processor.PostResponse(Financials(2, 'A', Reports));

        (await second.WaitAsync(Deadline)).Should().BeNull();
    }

    /// <summary>Keeps each log entry's level, message and exception.</summary>
    private sealed class RecordingLogger : ILogger<TsxCompanyProcessor> {
        public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Enqueue((logLevel, formatter(state, exception), exception));
        public List<(LogLevel Level, string Message, Exception? Exception)> At(LogLevel level) => Entries.Where(e => e.Level == level).ToList();
    }

    /// <summary>Feeds a complete set of responses for the attempt, as a page load that worked would.</summary>
    private static async Task<string?> PageWithData(TsxCompanyProcessor processor, int attempt) {
        Task<string?> done = processor.BeginAttempt(attempt);
        _ = processor.PostResponse(new GotResponse { Attempt = attempt, Url = QuoteUrl, Text = QuoteBody });
        _ = processor.PostResponse(Financials(attempt, 'Q', Reports));
        _ = processor.PostResponse(Financials(attempt, 'A', Reports));
        return await done;
    }

    private static NavigationException NavigationTimeout() => new("Navigation timeout of 60000 ms exceeded");

    [Fact]
    public async Task PageLoadTimeoutThatARetryRecovers_IsAWarning_NotAnError() {
        // R97: each page load that timed out was logged as an error with a stack trace (34 on the deploy laptop in
        // 12 hours), although the retry got the data every time.
        var logger = new RecordingLogger();
        TsxCompanyProcessor processor = await Start(logger);
        processor.RetryDelay = TimeSpan.Zero;
        processor.ScrapeAttempt = attempt => attempt == 1 ? throw NavigationTimeout() : PageWithData(processor, attempt);

        Result<TsxCompanyData> result = await processor.GetRawFinancials().WaitAsync(Deadline);

        result.Success.Should().BeTrue();
        logger.At(LogLevel.Error).Should().BeEmpty();
        logger.At(LogLevel.Warning).Should().ContainSingle(e => e.Message.Contains("Navigation timeout of 60000 ms exceeded"))
            .Which.Exception.Should().BeNull("an expected page-load failure needs no stack trace");
    }

    [Fact]
    public async Task PageLoadFailingEveryTry_IsOneError() {
        var logger = new RecordingLogger();
        TsxCompanyProcessor processor = await Start(logger);
        processor.RetryDelay = TimeSpan.Zero;
        processor.ScrapeAttempt = _ => throw NavigationTimeout();

        Result<TsxCompanyData> result = await processor.GetRawFinancials().WaitAsync(Deadline);

        result.Success.Should().BeFalse();
        logger.At(LogLevel.Warning).Should().HaveCount(3);
        logger.At(LogLevel.Error).Should().ContainSingle()
            .Which.Message.Should().Contain("3 attempts").And.Contain("Navigation timeout");
    }

    [Fact]
    public async Task UnexpectedException_IsStillAnErrorWithItsStackTrace() {
        var logger = new RecordingLogger();
        TsxCompanyProcessor processor = await Start(logger);
        processor.RetryDelay = TimeSpan.Zero;
        processor.ScrapeAttempt = attempt => attempt == 1 ? throw new InvalidOperationException("bug") : PageWithData(processor, attempt);

        Result<TsxCompanyData> result = await processor.GetRawFinancials().WaitAsync(Deadline);

        result.Success.Should().BeTrue();
        logger.At(LogLevel.Error).Should().ContainSingle().Which.Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Theory]
    [InlineData("""{"results":{"copyright":"c","count":0}}""", LogLevel.Warning)] // TMX has no annual reports for it
    [InlineData("""{"results":{"Company":{}}}""", LogLevel.Error)]                // anything else is still an error
    public async Task NoAnnualReports_IsAWarning_AnUnreadableResponseAnError(string annualBody, LogLevel expected) {
        // After R97, each company TMX has no annual reports for would have put one error in the log on every pass.
        var logger = new RecordingLogger();
        TsxCompanyProcessor processor = await Start(logger);
        processor.RetryDelay = TimeSpan.Zero;
        processor.ScrapeAttempt = async attempt => {
            Task<string?> done = processor.BeginAttempt(attempt);
            _ = processor.PostResponse(Financials(attempt, 'A', annualBody));
            return await done;
        };

        Result<TsxCompanyData> result = await processor.GetRawFinancials().WaitAsync(Deadline);

        result.Success.Should().BeFalse();
        logger.Entries.Where(e => e.Level >= LogLevel.Warning).Should().ContainSingle()
            .Which.Level.Should().Be(expected);
    }

    [Fact]
    public async Task GetRawFinancials_WhenEveryTryFailsForAnInstrumentNeverScraped_IsOneWarning() {
        // Next Steps 3.9: funds and bullion receipts with no financials (IGBT.UN, MNT, ...) fail every pass; that needs
        // nobody to act. The error stays for an instrument that used to scrape (PageLoadFailingEveryTry_IsOneError).
        var logger = new RecordingLogger();
        TsxCompanyProcessor processor = await Start(logger, neverScraped: true);
        processor.RetryDelay = TimeSpan.Zero;
        processor.ScrapeAttempt = _ => Task.FromResult<string?>("Timed out");

        Result<TsxCompanyData> result = await processor.GetRawFinancials().WaitAsync(Deadline);

        Assert.False(result.Success);
        Assert.Empty(logger.At(LogLevel.Error));
        var final = Assert.Single(logger.At(LogLevel.Warning), e => e.Message.Contains("failed after"));
        Assert.Contains("never scraped", final.Message);
    }
}
