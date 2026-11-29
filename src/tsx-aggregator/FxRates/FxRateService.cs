using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using dbm_persistence;
using InnoAndLogic.Scoring.Data.Fx;
using InnoAndLogic.Scoring.Rules.Common;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using tsx_aggregator.models;
using tsx_aggregator.Services;

namespace tsx_aggregator.FxRates;

/// <summary>
/// Keeps <c>scoring_shared.fx_rates</c> current (Shared Scoring LLD 14.1, T3b): at start-up and every
/// <see cref="FxRatesOptions.RefreshIntervalHours"/> after the previous fetch (other inputs don't postpone it), the shared core's refresher fetches the last
/// <see cref="FxRatesOptions.LookbackDays"/> days of every currency both consumers need against CAD, from the Bank of
/// Canada and, for a currency it fails for, Frankfurter (ECB). Stored rates are never changed. Pausable through
/// AdminService; a paused service fetches nothing. Off in appsettings.json, on in the compose environment only, so the
/// dev laptop stays passive.
/// </summary>
internal sealed class FxRateService : BackgroundService, IPausableService {
    public const string Name = "FxRates";

    private readonly FxRateRefresher _refresher;
    private readonly IDbmService _dbm;
    private readonly TimeProvider _time;
    private readonly ILogger<FxRateService> _logger;
    private readonly int _lookbackDays;
    private readonly Channel<FxRateInputBase> _inputChannel = Channel.CreateUnbounded<FxRateInputBase>();
    private long _reqId;

    public FxRateService(
        FxRateRefresher refresher, IDbmService dbm, IOptions<FxRatesOptions> options, TimeProvider time, ILogger<FxRateService> logger) {
        _refresher = refresher;
        _dbm = dbm;
        _time = time;
        _logger = logger;
        Interval = TimeSpan.FromHours(options.Value.RefreshIntervalHours);
        _lookbackDays = options.Value.LookbackDays;
    }

    public string ServiceName => Name;

    public bool IsPaused { get; private set; }

    /// <summary>How long the loop waits after an unexpected error, so a repeating error cannot spin.</summary>
    internal TimeSpan ErrorBackoff { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Time between scheduled fetches, from <see cref="FxRatesOptions.RefreshIntervalHours"/>; shorter in tests.</summary>
    internal TimeSpan Interval { get; init; }

    public Task SetPausedAsync(bool paused, CancellationToken ct) =>
        PausableService.SetPausedAsync(ServiceName, cts => new FxRatePauseServiceInput(NextReqId(), paused, cts), PostRequest, ct);

    internal bool PostRequest(FxRateInputBase input) => _inputChannel.Writer.TryWrite(input);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        try {
            await RestorePausedState(stoppingToken);
            _ = PostRequest(new FxRateTimeoutInput(NextReqId())); // fetch at start-up, not after the first interval
            DateTimeOffset nextFetch = _time.GetUtcNow() + Interval;

            while (!stoppingToken.IsCancellationRequested) {
                // Due a fixed interval after the previous one: a pause or resume in between doesn't postpone it.
                TimeSpan untilNextFetch = nextFetch - _time.GetUtcNow();
                using var intervalCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                intervalCts.CancelAfter(untilNextFetch > TimeSpan.Zero ? untilNextFetch : TimeSpan.Zero);

                FxRateInputBase? input = null;
                try {
                    input = await _inputChannel.Reader.ReadAsync(intervalCts.Token);
                    using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(input.CancellationToken, stoppingToken);
                    await Process(input, requestCts.Token);
                } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) {
                    break;
                } catch (OperationCanceledException) {
                    if (input is null) {
                        _ = PostRequest(new FxRateTimeoutInput(NextReqId()));
                        nextFetch = _time.GetUtcNow() + Interval;
                    } else {
                        _logger.LogInformation("FxRateService - request {ReqId} was cancelled by its caller", input.ReqId);
                        _ = input.Completed.TrySetCanceled();
                    }
                } catch (Exception ex) {
                    _logger.LogError(ex, "FxRateService - request failed, continuing in {ErrorBackoff}", ErrorBackoff);
                    _ = input?.Completed.TrySetException(ex);
                    await Task.Delay(ErrorBackoff, stoppingToken);
                }
            }
        } catch (OperationCanceledException) {
            _logger.LogInformation("FxRateService - stopping");
        } catch (Exception ex) {
            _logger.LogError(ex, "Error in FxRateService");
        }
    }

    private async Task Process(FxRateInputBase input, CancellationToken ct) {
        switch (input) {
            case FxRateTimeoutInput:
                if (IsPaused)
                    _logger.LogInformation("FxRateService - paused, no fetch");
                else
                    await RefreshRecent(ct);
                _ = input.Completed.TrySetResult(null);
                break;
            case FxRatePauseServiceInput pause:
                IsPaused = pause.PauseNotResume;
                await PausableService.PersistPausedStateAsync(_dbm, _logger, ServiceName, IsPaused, input, ct);
                break;
            default:
                _ = input.Completed.TrySetException(new InvalidOperationException($"Unknown input {input.GetType().Name}"));
                break;
        }
    }

    /// <summary>Fetches the last <see cref="FxRatesOptions.LookbackDays"/> days up to today (UTC) and logs the report.</summary>
    internal async Task RefreshRecent(CancellationToken ct) {
        DateOnly today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        DateOnly start = today.AddDays(-_lookbackDays);
        Result<FxRefreshReport> result = await _refresher.Refresh(FxRateRefresher.DefaultCurrencies, start, today, dryRun: false, ct);
        LogReport(_logger, start, today, result);
    }

    /// <summary>
    /// One line for the whole refresh, a warning per currency that needed the fallback, and an error when a currency got
    /// no rates or wasn't stored (so it shows in the deploy menu's error list).
    /// </summary>
    internal static void LogReport(ILogger logger, DateOnly start, DateOnly end, Result<FxRefreshReport> result) {
        string from = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string to = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        FxRefreshReport? report = result.Value;
        if (report is null) {
            logger.LogError("FxRateService - refresh {From}..{To} failed: {Error}", from, to, result.ErrorMessage);
            return;
        }
        List<string> perCurrency = new(report.Currencies.Count);
        foreach (FxCurrencyRefresh currency in report.Currencies)
            perCurrency.Add($"{currency.Currency} {currency.Source ?? "none"} {currency.RowsFetched}/{currency.RowsStored}");
        logger.LogInformation("FxRateService - refresh {From}..{To}: {Fetched} rates fetched, {Stored} new ({PerCurrency})",
            from, to, report.RowsFetched, report.RowsStored, string.Join(", ", perCurrency));
        foreach (FxCurrencyRefresh currency in report.Currencies) {
            if (currency.Source == FxSources.Frankfurter)
                logger.LogWarning("FxRateService - {Currency} came from Frankfurter: the Bank of Canada failed", currency.Currency);
        }
        if (result.IsFailure)
            logger.LogError("FxRateService - refresh {From}..{To}: {Error}", from, to, result.ErrorMessage);
    }

    private async Task RestorePausedState(CancellationToken ct) {
        (tsx_aggregator.shared.Result res, bool isPaused) = await _dbm.GetCommonServiceState(ServiceName, ct);
        if (!res.Success) {
            _logger.LogWarning("FxRateService - could not read the saved paused state, starting unpaused: {Error}", res.ErrMsg);
            return;
        }
        IsPaused = isPaused;
        if (isPaused)
            _logger.LogWarning("FxRateService - starting paused (saved state)");
    }

    private long NextReqId() => Interlocked.Increment(ref _reqId);
}
