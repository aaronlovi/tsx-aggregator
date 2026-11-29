using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using dbm_persistence;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using InnoAndLogic.Scoring.Data.Fx;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using tsx_aggregator.models;
using tsx_aggregator.shared;

namespace tsx_aggregator.Services;

/// <summary>
/// Operations-support gRPC endpoints (see admin.proto), used by tsx-ops. Pausing a service that runs in this
/// process goes through the service itself, so its in-memory state and the persisted state stay in step.
/// For a service that does not run in this process, the state is saved directly and applies when it next starts.
/// </summary>
internal sealed class AdminSvc : AdminService.AdminServiceBase {
    private readonly IReadOnlyList<IPausableService> _services;
    private readonly HashSet<string> _runningServiceNames;
    private readonly bool _aggregatorRuns;
    private readonly IDbmService _dbm;
    private readonly ILogger<AdminSvc> _logger;
    private readonly IEventQueueWaker? _eventQueueWaker;
    private readonly FxRateRefresher? _fxRefresher;
    private readonly TimeProvider _time;

    public AdminSvc(
        IEnumerable<IPausableService> services,
        IOptions<HostedServicesOptions> hostedServices,
        IDbmService dbm,
        ILogger<AdminSvc> logger,
        IEventQueueWaker? eventQueueWaker = null,
        FxRateRefresher? fxRefresher = null,
        TimeProvider? time = null) {

        _services = services.ToList();
        _dbm = dbm;
        _logger = logger;
        _eventQueueWaker = eventQueueWaker;
        _fxRefresher = fxRefresher;
        _time = time ?? TimeProvider.System;
        _aggregatorRuns = hostedServices.Value.RunAggregator ?? false;

        HostedServicesOptions options = hostedServices.Value;
        _runningServiceNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (IPausableService service in _services) {
            // Matches the hosted-service switches in Program.BuildHost.
            bool running = service.ServiceName switch {
                "Aggregator" => options.RunAggregator ?? false,
                "RawCollector" => options.RunRawCollector ?? false,
                FxRates.FxRateService.Name => options.RunFxRateService ?? false,
                _ => false,
            };
            if (running)
                _ = _runningServiceNames.Add(service.ServiceName);
        }
    }

    public override async Task<GetServiceStatusReply> GetServiceStatus(GetServiceStatusRequest request, ServerCallContext context) {
        var reply = new GetServiceStatusReply { Success = true };
        foreach (IPausableService service in _services.OrderBy(s => s.ServiceName, StringComparer.Ordinal)) {
            (Result res, bool isPaused) = await GetPausedState(service, context.CancellationToken);
            if (!res.Success)
                return new GetServiceStatusReply { Success = false, ErrorMessage = $"{service.ServiceName}: {res.ErrMsg}" };

            reply.Services.Add(new ServiceStatus {
                ServiceName = service.ServiceName,
                IsRunning = IsRunning(service),
                IsPaused = isPaused,
            });
        }
        return reply;
    }

    public override async Task<SetServicePausedReply> SetServicePaused(SetServicePausedRequest request, ServerCallContext context) {
        CancellationToken ct = context.CancellationToken;
        IPausableService? service = _services.FirstOrDefault(s => string.Equals(s.ServiceName, request.ServiceName, StringComparison.OrdinalIgnoreCase));
        if (service is null) {
            string known = string.Join(", ", _services.Select(s => s.ServiceName).Order(StringComparer.Ordinal));
            return new SetServicePausedReply { Success = false, ErrorMessage = $"Unknown service '{request.ServiceName}'. Pausable services: {known}" };
        }

        try {
            (Result res, bool wasPaused) = await GetPausedState(service, ct);
            if (!res.Success)
                return new SetServicePausedReply { Success = false, ErrorMessage = res.ErrMsg };

            bool running = IsRunning(service);
            _logger.LogWarning("AdminSvc - {Action} {ServiceName} (running: {Running}, was paused: {WasPaused})",
                request.Paused ? "pause" : "resume", service.ServiceName, running, wasPaused);

            if (running) {
                await service.SetPausedAsync(request.Paused, ct);
            } else if (wasPaused != request.Paused) {
                res = await _dbm.PersistCommonServiceState(request.Paused, service.ServiceName, ct);
                if (!res.Success)
                    return new SetServicePausedReply { Success = false, ErrorMessage = res.ErrMsg, WasPaused = wasPaused, IsPaused = wasPaused };
            }

            (res, bool isPaused) = await GetPausedState(service, ct);
            return new SetServicePausedReply {
                Success = res.Success,
                ErrorMessage = res.ErrMsg,
                WasPaused = wasPaused,
                IsPaused = isPaused,
                AppliedToRunningService = running,
            };
        } catch (OperationCanceledException) {
            return new SetServicePausedReply { Success = false, ErrorMessage = "Canceled" };
        } catch (Exception ex) {
            _logger.LogError(ex, "AdminSvc - SetServicePaused failed for {ServiceName}", service.ServiceName);
            return new SetServicePausedReply { Success = false, ErrorMessage = ex.Message };
        }
    }

    public override async Task<RequeueInstrumentsReply> RequeueInstruments(RequeueInstrumentsRequest request, ServerCallContext context) {
        CancellationToken ct = context.CancellationToken;
        if (!request.All && request.InstrumentSymbols.Count == 0)
            return new RequeueInstrumentsReply { Success = false, ErrorMessage = "Give instrument symbols, or all" };

        try {
            (Result res, IReadOnlyList<RequeueCandidateDto> candidates) = await _dbm.GetRequeueCandidates(ct);
            if (!res.Success)
                return new RequeueInstrumentsReply { Success = false, ErrorMessage = res.ErrMsg };

            RequeuePlan plan = RequeuePlanner.Plan(candidates, request.All ? null : request.InstrumentSymbols);
            var reply = new RequeueInstrumentsReply { Success = true };
            reply.QueuedSymbols.AddRange(plan.ToQueue.Select(c => c.InstrumentSymbol));
            reply.AlreadyPendingSymbols.AddRange(plan.AlreadyPending);
            reply.NoRawDataSymbols.AddRange(plan.NoRawData);
            reply.UnknownSymbols.AddRange(plan.Unknown);

            // A typo shouldn't half-run a requeue: unknown symbols queue nothing.
            if (plan.Unknown.Count > 0) {
                reply.Success = false;
                reply.ErrorMessage = $"Not listed instruments: {string.Join(", ", plan.Unknown)}. Nothing queued.";
                return reply;
            }

            if (!request.Execute || plan.ToQueue.Count == 0)
                return reply;

            _logger.LogWarning("AdminSvc - requeue: queueing RawDataChanged for {Count} instruments", plan.ToQueue.Count);
            res = await _dbm.InsertRawDataChangedEvents([.. plan.ToQueue.Select(c => c.InstrumentId)], ct);
            if (!res.Success)
                return new RequeueInstrumentsReply { Success = false, ErrorMessage = res.ErrMsg };

            reply.Executed = true;
            if (_aggregatorRuns && _eventQueueWaker is not null) {
                _eventQueueWaker.CheckForEventsNow();
                reply.AggregatorWoken = true;
            }
            return reply;
        } catch (OperationCanceledException) {
            return new RequeueInstrumentsReply { Success = false, ErrorMessage = "Canceled" };
        } catch (Exception ex) {
            _logger.LogError(ex, "AdminSvc - RequeueInstruments failed");
            return new RequeueInstrumentsReply { Success = false, ErrorMessage = ex.Message };
        }
    }

    public override async Task<RepairMergedReportsReply> RepairMergedReports(RepairMergedReportsRequest request, ServerCallContext context) {
        CancellationToken ct = context.CancellationToken;
        try {
            (Result res, IReadOnlyList<MergedReportCandidateDto> candidates) = await _dbm.GetMergedReportCandidates(ct);
            if (!res.Success)
                return new RepairMergedReportsReply { Success = false, ErrorMessage = res.ErrMsg };

            MergedReportPlan plan = MergedReportPlanner.Plan(candidates, request.InstrumentSymbols);
            var reply = new RepairMergedReportsReply { Success = true };
            reply.Reports.AddRange(plan.Items.Select(ToMergedReport));
            reply.NotFoundSymbols.AddRange(plan.NotFoundSymbols);

            // A typo shouldn't half-run a repair: a symbol with nothing to show resets nothing.
            if (plan.NotFoundSymbols.Count > 0) {
                reply.Success = false;
                reply.ErrorMessage = $"No merged reports found for: {string.Join(", ", plan.NotFoundSymbols)}. Nothing reset.";
                return reply;
            }

            long[] toReset = [.. plan.Items.Where(i => i.Reset).Select(i => i.Report.InstrumentReportId)];
            if (!request.Execute || toReset.Length == 0)
                return reply;

            _logger.LogWarning("AdminSvc - merged reports: resetting {Count} raw reports: {InstrumentReportIds}", toReset.Length, toReset);
            res = await _dbm.ResetRawReports(toReset, ct);
            if (!res.Success)
                return new RepairMergedReportsReply { Success = false, ErrorMessage = res.ErrMsg };

            reply.Executed = true;
            if (_aggregatorRuns && _eventQueueWaker is not null) {
                _eventQueueWaker.CheckForEventsNow();
                reply.AggregatorWoken = true;
            }
            return reply;
        } catch (OperationCanceledException) {
            return new RepairMergedReportsReply { Success = false, ErrorMessage = "Canceled" };
        } catch (Exception ex) {
            _logger.LogError(ex, "AdminSvc - RepairMergedReports failed");
            return new RepairMergedReportsReply { Success = false, ErrorMessage = ex.Message };
        }
    }

    private static MergedReport ToMergedReport(MergedReportPlanItem item) => new() {
        CompanySymbol = item.Report.CompanySymbol,
        InstrumentSymbol = item.Report.InstrumentSymbol,
        InstrumentReportId = item.Report.InstrumentReportId,
        ReportType = item.Report.ReportType,
        ReportPeriodType = item.Report.ReportPeriodType,
        ReportDate = item.Report.ReportDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        OtherReportDate = item.OtherReportDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Finding = item.Finding,
        Reset = item.Reset,
    };

    private bool IsRunning(IPausableService service) => _runningServiceNames.Contains(service.ServiceName);

    /// <summary>The live state for a running service; the saved state otherwise.</summary>
    private async Task<(Result, bool)> GetPausedState(IPausableService service, CancellationToken ct) {
        if (IsRunning(service))
            return (Result.SUCCESS, service.IsPaused);
        return await _dbm.GetCommonServiceState(service.ServiceName, ct);
    }

    public override async Task<GetCurrencyOverridesReply> GetCurrencyOverrides(GetCurrencyOverridesRequest request, ServerCallContext context) {
        try {
            (Result res, IReadOnlyList<ReportingCurrencyOverrideDto> overrides) = await _dbm.GetReportingCurrencyOverrides(context.CancellationToken);
            if (!res.Success)
                return new GetCurrencyOverridesReply { Success = false, ErrorMessage = res.ErrMsg };

            var reply = new GetCurrencyOverridesReply { Success = true };
            reply.Overrides.AddRange(overrides.Select(o => new CurrencyOverride {
                InstrumentSymbol = o.InstrumentSymbol,
                Currency = o.Currency,
                Reason = o.Reason,
                CreatedDate = Timestamp.FromDateTimeOffset(o.CreatedDate),
            }));
            return reply;
        } catch (OperationCanceledException) {
            return new GetCurrencyOverridesReply { Success = false, ErrorMessage = "Canceled" };
        } catch (Exception ex) {
            _logger.LogError(ex, "AdminSvc - GetCurrencyOverrides failed");
            return new GetCurrencyOverridesReply { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <summary>
    /// Sets or clears a listed instrument's reporting-currency override (X1). The currency must be one with a rate, so
    /// the figures can be converted; a reason is required when setting.
    /// </summary>
    /// <summary>
    /// Fetches FX rates into scoring_shared.fx_rates with the shared core's refresher (Shared Scoring LLD 14.1, T3c), for
    /// tsx-ops fx-refresh: a backfill, or a gap the FX service's 10-day lookback missed. Runs here, not in the FX service,
    /// so it works whether or not that service runs in this process; stored rates are never changed, so a scheduled
    /// refresh at the same time does no harm. A dry run fetches without storing.
    /// </summary>
    public override async Task<RefreshFxRatesReply> RefreshFxRates(RefreshFxRatesRequest request, ServerCallContext context) {
        if (_fxRefresher is null)
            return new RefreshFxRatesReply { Success = false, ErrorMessage = "tsx-aggregator runs without a database here: there is no fx_rates table" };

        DateOnly today = DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);
        if (!TryParseOptionalIsoDate(request.StartDate, FxRateRefresher.BackfillStart, out DateOnly start))
            return new RefreshFxRatesReply { Success = false, ErrorMessage = $"start_date '{request.StartDate}' is not yyyy-MM-dd" };
        if (!TryParseOptionalIsoDate(request.EndDate, today, out DateOnly end))
            return new RefreshFxRatesReply { Success = false, ErrorMessage = $"end_date '{request.EndDate}' is not yyyy-MM-dd" };
        if (start > end)
            return new RefreshFxRatesReply { Success = false, ErrorMessage = $"start_date {Utilities.ToIsoDate(start)} is after end_date {Utilities.ToIsoDate(end)}" };
        if (end > today)
            return new RefreshFxRatesReply { Success = false, ErrorMessage = $"end_date {Utilities.ToIsoDate(end)} is in the future (today is {Utilities.ToIsoDate(today)} UTC)" };
        IReadOnlyList<string> currencies = request.Currencies.Count == 0 ? FxRateRefresher.DefaultCurrencies : DistinctUpperCase(request.Currencies);

        try {
            if (request.Execute)
                _logger.LogWarning("AdminSvc - FX refresh {Start}..{End} for {Currencies}", Utilities.ToIsoDate(start), Utilities.ToIsoDate(end), string.Join(",", currencies));
            InnoAndLogic.Scoring.Rules.Common.Result<FxRefreshReport> result =
                await _fxRefresher.Refresh(currencies, start, end, dryRun: !request.Execute, context.CancellationToken);
            var reply = new RefreshFxRatesReply {
                Success = result.IsSuccess,
                ErrorMessage = result.IsSuccess ? string.Empty : result.ErrorMessage,
                StartDate = Utilities.ToIsoDate(start),
                EndDate = Utilities.ToIsoDate(end),
            };
            if (result.Value is FxRefreshReport report) {
                reply.Executed = !report.DryRun;
                reply.RowsFetched = report.RowsFetched;
                reply.RowsStored = report.RowsStored;
                foreach (FxCurrencyRefresh currency in report.Currencies) {
                    reply.Currencies.Add(new FxCurrencyRefreshResult {
                        Currency = currency.Currency, Source = currency.Source ?? string.Empty, RowsFetched = currency.RowsFetched,
                        RowsStored = currency.RowsStored, Failure = currency.Failure ?? string.Empty,
                    });
                }
            }
            if (request.Execute)
                FxRates.FxRefreshLog.Report(_logger, start, end, result);
            return reply;
        } catch (OperationCanceledException) {
            return new RefreshFxRatesReply { Success = false, ErrorMessage = "Canceled" };
        } catch (Exception ex) {
            _logger.LogError(ex, "AdminSvc - RefreshFxRates failed");
            return new RefreshFxRatesReply { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <summary>An empty field is <paramref name="whenEmpty"/>; anything else must be yyyy-MM-dd.</summary>
    private static bool TryParseOptionalIsoDate(string text, DateOnly whenEmpty, out DateOnly date) {
        if (string.IsNullOrWhiteSpace(text)) {
            date = whenEmpty;
            return true;
        }
        return Utilities.TryParseIsoDate(text, out date);
    }

    /// <summary>The requested currency codes, trimmed and upper-cased, each once, in the order asked.</summary>
    private static List<string> DistinctUpperCase(IEnumerable<string> requested) {
        List<string> currencies = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string code in requested) {
            string currency = code.Trim().ToUpperInvariant();
            if (seen.Add(currency))
                currencies.Add(currency);
        }
        return currencies;
    }

    /// <summary>The currencies an override may name: CAD (the pivot) and the series the FX service fetches into fx_rates.</summary>
    private static readonly IReadOnlyList<string> CurrenciesWithRatesInOrder = [FxSources.PivotCurrency, .. FxRateRefresher.DefaultCurrencies];

    private static readonly HashSet<string> CurrenciesWithRates = new(CurrenciesWithRatesInOrder, StringComparer.Ordinal);

    public override async Task<SetCurrencyOverrideReply> SetCurrencyOverride(SetCurrencyOverrideRequest request, ServerCallContext context) {
        CancellationToken ct = context.CancellationToken;
        string symbol = request.InstrumentSymbol.Trim().ToUpperInvariant();
        string currency = request.Currency.Trim().ToUpperInvariant();
        string reason = request.Reason.Trim();
        bool clear = currency.Length == 0;

        if (!clear && !CurrenciesWithRates.Contains(currency))
            return new SetCurrencyOverrideReply { Success = false, ErrorMessage = $"{currency} has no rate: use one of {string.Join(", ", CurrenciesWithRatesInOrder)}" };
        if (!clear && reason.Length == 0)
            return new SetCurrencyOverrideReply { Success = false, ErrorMessage = "Give a reason (where the currency was checked)" };

        try {
            (Result res, IReadOnlyList<RequeueCandidateDto> instruments) = await _dbm.GetRequeueCandidates(ct);
            if (!res.Success)
                return new SetCurrencyOverrideReply { Success = false, ErrorMessage = res.ErrMsg };
            RequeueCandidateDto? instrument = instruments.FirstOrDefault(i => string.Equals(i.InstrumentSymbol, symbol, StringComparison.Ordinal));
            if (instrument is null)
                return new SetCurrencyOverrideReply { Success = false, ErrorMessage = $"{symbol} is not a listed instrument" };

            (res, IReadOnlyList<ReportingCurrencyOverrideDto> overrides) = await _dbm.GetReportingCurrencyOverrides(ct);
            if (!res.Success)
                return new SetCurrencyOverrideReply { Success = false, ErrorMessage = res.ErrMsg };
            string previous = overrides.FirstOrDefault(o => o.InstrumentId == instrument.InstrumentId)?.Currency ?? string.Empty;

            var reply = new SetCurrencyOverrideReply { Success = true, PreviousCurrency = previous };
            if (!request.Execute || (clear && previous.Length == 0))
                return reply;

            _logger.LogWarning("AdminSvc - reporting currency override for {Symbol}: {Previous} -> {Currency} ({Reason})",
                symbol, previous.Length == 0 ? "(none)" : previous, clear ? "(none)" : currency, reason);
            res = await _dbm.SetReportingCurrencyOverride(instrument.InstrumentId, clear ? null : currency, reason, DateTimeOffset.UtcNow, ct);
            if (!res.Success)
                return new SetCurrencyOverrideReply { Success = false, ErrorMessage = res.ErrMsg };

            reply.Executed = true;
            return reply;
        } catch (OperationCanceledException) {
            return new SetCurrencyOverrideReply { Success = false, ErrorMessage = "Canceled" };
        } catch (Exception ex) {
            _logger.LogError(ex, "AdminSvc - SetCurrencyOverride failed");
            return new SetCurrencyOverrideReply { Success = false, ErrorMessage = ex.Message };
        }
    }
}
