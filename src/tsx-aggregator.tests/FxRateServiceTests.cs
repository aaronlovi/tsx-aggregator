using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using dbm_persistence;
using InnoAndLogic.Scoring.Data.Fx;
using InnoAndLogic.Scoring.Rules.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using tsx_aggregator.FxRates;
using tsx_aggregator.models;
using Xunit;
using TsxResult = tsx_aggregator.shared.Result;

namespace tsx_aggregator.tests;

/// <summary>One fetch a fake FX source was asked for.</summary>
/// <param name="Currencies">The currencies asked for, in order.</param>
/// <param name="Start">The first day asked for.</param>
/// <param name="End">The last day asked for.</param>
internal sealed record FxFetchCall(IReadOnlyList<string> Currencies, DateOnly Start, DateOnly End);

/// <summary>One log line a test logger kept.</summary>
/// <param name="Level">Its level.</param>
/// <param name="Message">Its formatted text.</param>
internal sealed record LoggedLine(LogLevel Level, string Message);

/// <summary>
/// A fake FX source: one row per currency for the last day asked (also one for the first with <paramref name="bothEnds"/>),
/// or a failure for a currency in <see cref="Failing"/>.
/// </summary>
internal sealed class FakeFxFetcher(string source, bool bothEnds = false) : IFxRateFetcher {
    public string Source { get; } = source;

    public List<FxFetchCall> Calls { get; } = new();

    public HashSet<string> Failing { get; } = new();

    public Task<Result<IReadOnlyList<FxRateRow>>> Fetch(IReadOnlyList<string> currencies, DateOnly start, DateOnly end, CancellationToken ct) {
        lock (Calls)
            Calls.Add(new FxFetchCall(new List<string>(currencies), start, end));
        List<FxRateRow> rows = new();
        foreach (string currency in currencies) {
            if (Failing.Contains(currency))
                return Task.FromResult(Result<IReadOnlyList<FxRateRow>>.Failure(ErrorCodes.FetchFailed, "down"));
            if (bothEnds)
                rows.Add(Row(currency, start));
            rows.Add(Row(currency, end));
        }
        return Task.FromResult(Result<IReadOnlyList<FxRateRow>>.Success(rows));
    }

    private FxRateRow Row(string currency, DateOnly date) => Source == FxSources.BankOfCanada
        ? new FxRateRow(date, currency, "CAD", 1.5m, Source)
        : new FxRateRow(date, "CAD", currency, 0.6m, Source);
}

/// <summary>A fake store that keeps every row it is given.</summary>
internal sealed class FakeFxStore : IFxRateStore {
    public List<FxRateRow> Stored { get; } = new();

    public Task<Result<int>> Upsert(IReadOnlyList<FxRateRow> rows, CancellationToken ct) {
        lock (Stored)
            Stored.AddRange(rows);
        return Task.FromResult(Result<int>.Success(rows.Count));
    }
}

/// <summary>A clock stopped at one instant.</summary>
internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider {
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>The FX rate hosted service (Shared Scoring LLD 14.1, T3b).</summary>
public sealed class FxRateServiceTests : IAsyncDisposable {
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 14, 30, 0, TimeSpan.Zero);

    private readonly FakeFxFetcher _boc = new(FxSources.BankOfCanada);
    private readonly FakeFxFetcher _frankfurter = new(FxSources.Frankfurter);
    private readonly FakeFxStore _store = new();
    private readonly Mock<IDbmService> _dbm = new(MockBehavior.Strict);
    private readonly Dictionary<string, bool> _savedState = new();
    private FxRateService? _service;

    public FxRateServiceTests() {
        _ = _dbm.Setup(d => d.GetCommonServiceState(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => (TsxResult.SUCCESS, _savedState.GetValueOrDefault(name)));
        _ = _dbm.Setup(d => d.PersistCommonServiceState(It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((bool paused, string name, CancellationToken _) => {
                _savedState[name] = paused;
                return TsxResult.SUCCESS;
            });
    }

    public async ValueTask DisposeAsync() {
        if (_service is not null) {
            await _service.StopAsync(CancellationToken.None);
            _service.Dispose();
        }
    }

    private sealed class ListLogger : ILogger<FxRateService> {
        public List<LoggedLine> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel level) => true;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format) {
            lock (Lines)
                Lines.Add(new LoggedLine(level, format(state, ex)));
        }

        public bool Has(LogLevel level, string text) {
            lock (Lines) {
                foreach (LoggedLine line in Lines) {
                    if (line.Level == level && line.Message.Contains(text, StringComparison.Ordinal))
                        return true;
                }
                return false;
            }
        }

        public bool HasAtLeast(LogLevel level) {
            lock (Lines) {
                foreach (LoggedLine line in Lines) {
                    if (line.Level >= level)
                        return true;
                }
                return false;
            }
        }
    }

    private FxRateService Create(ILogger<FxRateService>? logger = null, TimeSpan? interval = null, TimeProvider? time = null) =>
        _service = new FxRateService(new FxRateRefresher(_boc, _frankfurter, _store), _dbm.Object,
            Options.Create(new FxRatesOptions { RefreshIntervalHours = 6, LookbackDays = 10 }), time ?? new FixedTimeProvider(Now),
            logger ?? NullLogger<FxRateService>.Instance) { ErrorBackoff = TimeSpan.Zero, Interval = interval ?? TimeSpan.FromHours(6) };

    /// <summary>Completed fetch rounds: each asks the Bank of Canada once per default currency.</summary>
    private int FetchRounds() {
        lock (_boc.Calls)
            return _boc.Calls.Count / FxRateRefresher.DefaultCurrencies.Count;
    }

    private static async Task Until(Func<bool> condition) {
        using var cts = new CancellationTokenSource(Deadline);
        while (!condition())
            await Task.Delay(10, cts.Token);
    }

    [Fact]
    public async Task RefreshRecent_WhenCalled_FetchesEveryDefaultCurrencyFromLookbackDaysBeforeTodayUtc() {
        FxRateService service = Create();

        await service.RefreshRecent(CancellationToken.None);

        Assert.Equal(FxRateRefresher.DefaultCurrencies.Count, _boc.Calls.Count);
        for (int i = 0; i < _boc.Calls.Count; i++) {
            Assert.Equal(new[] { FxRateRefresher.DefaultCurrencies[i] }, _boc.Calls[i].Currencies);
            Assert.Equal(new DateOnly(2026, 11, 19), _boc.Calls[i].Start);
            Assert.Equal(new DateOnly(2026, 11, 29), _boc.Calls[i].End);
        }
        Assert.Equal(FxRateRefresher.DefaultCurrencies.Count, _store.Stored.Count);
        Assert.Empty(_frankfurter.Calls);
    }

    [Fact]
    public async Task Start_WhenNotPaused_FetchesAtOnce() {
        FxRateService service = Create();

        await service.StartAsync(CancellationToken.None);
        await Until(() => FetchRounds() == 1);

        Assert.NotEmpty(_store.Stored);
    }

    [Fact]
    public async Task Start_WhenAPauseWasSaved_FetchesNothing() {
        _savedState[FxRateService.Name] = true;
        var logger = new ListLogger();
        FxRateService service = Create(logger);

        await service.StartAsync(CancellationToken.None);
        await Until(() => logger.Has(LogLevel.Information, "paused, no fetch"));

        Assert.True(service.IsPaused);
        Assert.Empty(_boc.Calls);
    }

    [Fact]
    public async Task SetPausedAsync_WhenPausedThenResumed_SavesEachStateAndSkipsOnlyThePausedFetch() {
        FxRateService service = Create();
        await service.StartAsync(CancellationToken.None);
        await Until(() => FetchRounds() == 1);

        await service.SetPausedAsync(true, CancellationToken.None).WaitAsync(Deadline);
        Assert.True(_savedState[FxRateService.Name]);
        var timeout = new FxRateTimeoutInput(100);
        Assert.True(service.PostRequest(timeout));
        await timeout.Completed.Task.WaitAsync(Deadline);
        Assert.Equal(1, FetchRounds());

        await service.SetPausedAsync(false, CancellationToken.None).WaitAsync(Deadline);
        Assert.False(_savedState[FxRateService.Name]);
        var next = new FxRateTimeoutInput(101);
        Assert.True(service.PostRequest(next));
        await next.Completed.Task.WaitAsync(Deadline);
        Assert.Equal(2, FetchRounds());
    }

    [Fact]
    public async Task RefreshRecent_WhenTheBankOfCanadaFailsForOneCurrency_WarnsAndStoresFrankfurtersRates() {
        _ = _boc.Failing.Add("GBP");
        var logger = new ListLogger();
        FxRateService service = Create(logger);

        await service.RefreshRecent(CancellationToken.None);

        FxFetchCall fallback = Assert.Single(_frankfurter.Calls);
        Assert.Equal(new[] { "GBP" }, fallback.Currencies);
        Assert.Contains(_store.Stored, r => r.QuoteCurrency == "GBP" && r.Source == FxSources.Frankfurter);
        Assert.True(logger.Has(LogLevel.Warning, "GBP came from Frankfurter"));
        Assert.False(logger.HasAtLeast(LogLevel.Error));
        Assert.True(logger.Has(LogLevel.Information, "refresh 2026-11-19..2026-11-29:"));
    }

    [Fact]
    public async Task RefreshRecent_WhenBothSourcesFailForACurrency_LogsAnErrorAndStoresTheRest() {
        _ = _boc.Failing.Add("BRL");
        _ = _frankfurter.Failing.Add("BRL");
        var logger = new ListLogger();
        FxRateService service = Create(logger);

        await service.RefreshRecent(CancellationToken.None);

        Assert.True(logger.Has(LogLevel.Error, "BRL"));
        Assert.Equal(FxRateRefresher.DefaultCurrencies.Count - 1, _store.Stored.Count);
        Assert.True(logger.Has(LogLevel.Information, "BRL none 0/0"));
    }

    [Fact]
    public async Task ExecuteAsync_WhenPausesKeepArriving_StillFetchesOnSchedule() {
        // The interval counts from the previous fetch: a stream of pause/resume requests must not postpone it.
        FxRateService service = Create(interval: TimeSpan.FromMilliseconds(300), time: TimeProvider.System);
        await service.StartAsync(CancellationToken.None);
        await Until(() => FetchRounds() == 1);

        using var stopPausing = new CancellationTokenSource();
        Task pausing = Task.Run(async () => {
            while (!stopPausing.IsCancellationRequested) {
                await service.SetPausedAsync(false, CancellationToken.None);
                await Task.Delay(50);
            }
        });
        await Until(() => FetchRounds() >= 2);
        stopPausing.Cancel();
        await pausing;
    }

    [Fact]
    public void Report_WhenTheRefreshFailedWithoutAReport_LogsAnError() {
        var logger = new ListLogger();

        FxRefreshLog.Report(logger, new DateOnly(2026, 11, 19), new DateOnly(2026, 11, 29),
            Result<FxRefreshReport>.Failure(ErrorCodes.InvalidInput, "'XX' is not a currency code"));

        Assert.True(logger.Has(LogLevel.Error, "refresh 2026-11-19..2026-11-29 failed: 'XX' is not a currency code"));
    }

    [Theory]
    [InlineData(0, 10, 30)]
    [InlineData(169, 10, 30)]
    [InlineData(6, 0, 30)]
    [InlineData(6, 61, 30)]
    [InlineData(6, 10, 4)]
    [InlineData(6, 10, 301)]
    public void FxRatesOptions_WhenOutOfRange_FailValidation(int hours, int lookbackDays, int timeoutSeconds) {
        var options = new FxRatesOptions { RefreshIntervalHours = hours, LookbackDays = lookbackDays, HttpTimeoutSeconds = timeoutSeconds };

        Assert.False(System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
            options, new System.ComponentModel.DataAnnotations.ValidationContext(options), null, validateAllProperties: true));
    }

    [Fact]
    public void FxRatesOptions_WhenDefault_PassValidation() {
        var options = new FxRatesOptions();

        Assert.True(System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
            options, new System.ComponentModel.DataAnnotations.ValidationContext(options), null, validateAllProperties: true));
    }
}
