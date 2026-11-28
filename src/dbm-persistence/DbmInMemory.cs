using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using tsx_aggregator.models;
using tsx_aggregator.shared;

namespace dbm_persistence;

public sealed class DbmInMemory : IDbmService {
    private readonly ILogger<DbmInMemory> _logger;

    // Generator
    private ulong _lastUsed;
    private readonly object _lock;

    private readonly DbmInMemoryData _data;

    public DbmInMemory(IServiceProvider svp) {
        _logger = svp.GetRequiredService<ILogger<DbmInMemory>>();
        _lock = new();
        _data = new();
        _logger.LogWarning("DbmInMemory is instantiated: persistence in RAM only");
    }

    #region GENERATOR

    public ValueTask<ulong> GetNextId64(CancellationToken ct) => GetIdRange64(1, ct);

    public ValueTask<ulong> GetIdRange64(uint count, CancellationToken ct) {
        if (count == 0)
            throw new ArgumentOutOfRangeException(nameof(count), "Count cannot be 0");

        // Always in memory
        lock (_lock) {
            var result = _lastUsed + 1;
            _lastUsed += count;
            return ValueTask.FromResult(result);
        }
    }

    #endregion

    #region AGGREGATED

    public ValueTask<(Result, InstrumentEventExDto?)> GetNextInstrumentEvent(CancellationToken ct) {
        lock (_data) {
            InstrumentEventExDto? bestPotentialEvent = _data.GetNextInstrumentEvent();
            return ValueTask.FromResult((Result.SUCCESS, bestPotentialEvent));
        }
    }

    public ValueTask<(Result, IReadOnlyList<CurrentInstrumentRawDataReportDto>)> GetCurrentInstrumentReports(long instrumentId, CancellationToken ct) {
        lock (_data) {
            List<CurrentInstrumentRawDataReportDto> reports = _data.GetCurrentInstrumentReports(instrumentId);
            return ValueTask.FromResult<(Result, IReadOnlyList<CurrentInstrumentRawDataReportDto>)>((Result.SUCCESS, reports));
        }
    }

    public ValueTask<Result> MarkInstrumentEventAsProcessed(InstrumentEventExDto dto, CancellationToken ct) {
        lock (_data) {
            _data.MarkInstrumentEventAsProcessed(dto.InstrumentId, dto.EventType, dto.InstrumentEvent.EventDate);
        }

        return ValueTask.FromResult(Result.SUCCESS);
    }

    public ValueTask<Result> InsertProcessedCompanyReport(ProcessedInstrumentReportDto dto, CancellationToken ct) {
        lock (_data) {
            _data.InsertProcessedCompanyReport(dto);
        }

        return ValueTask.FromResult(Result.SUCCESS);
    }

    #endregion

    #region RAW

    public ValueTask<(Result, IReadOnlyList<RequeueCandidateDto>)> GetRequeueCandidates(CancellationToken ct) {
        lock (_data) {
            return ValueTask.FromResult<(Result, IReadOnlyList<RequeueCandidateDto>)>((Result.SUCCESS, _data.GetRequeueCandidates()));
        }
    }

    // Reporting-currency overrides (X1): current ones only, by instrument id
    private readonly Dictionary<long, ReportingCurrencyOverrideDto> _currencyOverrides = [];

    public ValueTask<(Result, IReadOnlyList<ReportingCurrencyOverrideDto>)> GetReportingCurrencyOverrides(CancellationToken ct) {
        lock (_currencyOverrides) {
            return ValueTask.FromResult<(Result, IReadOnlyList<ReportingCurrencyOverrideDto>)>(
                (Result.SUCCESS, [.. _currencyOverrides.Values.OrderBy(o => o.InstrumentSymbol, StringComparer.Ordinal)]));
        }
    }

    public ValueTask<Result> SetReportingCurrencyOverride(long instrumentId, string? currency, string reason, DateTimeOffset now, CancellationToken ct) {
        string symbol;
        lock (_data) {
            symbol = _data.GetRequeueCandidates().FirstOrDefault(c => c.InstrumentId == instrumentId)?.InstrumentSymbol ?? string.Empty;
        }
        lock (_currencyOverrides) {
            if (currency is null)
                _ = _currencyOverrides.Remove(instrumentId);
            else
                _currencyOverrides[instrumentId] = new ReportingCurrencyOverrideDto(instrumentId, symbol, currency, reason, now);
        }
        return ValueTask.FromResult(Result.SUCCESS);
    }

    public ValueTask<Result> InsertRawDataChangedEvents(IReadOnlyCollection<long> instrumentIds, CancellationToken ct) {
        lock (_data) {
            foreach (long instrumentId in instrumentIds)
                _data.InsertInstrumentEvent(new InstrumentEventDto(instrumentId, DateTimeOffset.UtcNow, (int)Constants.CompanyEventTypes.RawDataChanged, false));
        }
        return ValueTask.FromResult(Result.SUCCESS);
    }

    // The in-memory fake starts empty, so it never holds reports merged before review R31.
    public ValueTask<(Result, IReadOnlyList<MergedReportCandidateDto>)> GetMergedReportCandidates(CancellationToken ct) =>
        ValueTask.FromResult<(Result, IReadOnlyList<MergedReportCandidateDto>)>((Result.SUCCESS, []));

    public ValueTask<Result> ResetRawReports(IReadOnlyCollection<long> instrumentReportIds, CancellationToken ct) =>
        ValueTask.FromResult(Result.SetFailure("Not supported in memory"));

    public ValueTask<(Result, IReadOnlyList<InstrumentDto>)> GetInstrumentList(CancellationToken ct) {
        lock (_data) {
            IReadOnlyList<InstrumentDto> instrumentList = _data.GetInstrumentList();
            return ValueTask.FromResult<(Result, IReadOnlyList<InstrumentDto>)>((Result.SUCCESS, instrumentList));
        }
    }

    public ValueTask<(Result, IReadOnlyDictionary<InstrumentKey, long>)> GetObsoletedInstrumentIds(CancellationToken ct) {
        lock (_data) {
            IReadOnlyDictionary<InstrumentKey, long> instrumentIdsByKey = _data.GetObsoletedInstrumentIds();
            return ValueTask.FromResult<(Result, IReadOnlyDictionary<InstrumentKey, long>)>((Result.SUCCESS, instrumentIdsByKey));
        }
    }

    public ValueTask<Result> UpdateInstrumentList(IReadOnlyList<InstrumentDto> newInstrumentList, IReadOnlyList<InstrumentDto> revivedInstrumentList, IReadOnlyList<InstrumentDto> obsoletedInstrumentList, CancellationToken ct) {
        lock (_data) {
            _data.UpdateInstrumentList(newInstrumentList, revivedInstrumentList, obsoletedInstrumentList);
        }
        return ValueTask.FromResult(Result.SUCCESS);
    }

    public ValueTask<(Result, ApplicationCommonState?)> GetApplicationCommonState(CancellationToken ct) {
        lock (_data) {
            ApplicationCommonState? stateFsmState = _data.GetApplicationCommonState();
            Result res = stateFsmState == null ? Result.SetFailure("No state found") : Result.SUCCESS;
            return ValueTask.FromResult<(Result, ApplicationCommonState?)>((res, stateFsmState));
        }
    }

    public ValueTask<Result> PersistStateFsmState(ApplicationCommonState stateFsmState, CancellationToken ct) {
        lock (_data) {
            _data.SetStateFsmState(stateFsmState);
        }
        return ValueTask.FromResult(Result.SUCCESS);
    }

    public ValueTask<Result> UpdateNextTimeToFetchQuotes(DateTime nextTimeToFetchQuotes, CancellationToken ct) {
        lock (_data) {
            _data.UpdateNextTimeToFetchQuote(nextTimeToFetchQuotes);
        }
        return ValueTask.FromResult(Result.SUCCESS);
    }

    public ValueTask<(Result, IReadOnlyList<CurrentInstrumentRawDataReportDto>)> GetRawFinancialsByInstrumentId(long instrumentId, CancellationToken ct) {
        lock (_data) {
            IReadOnlyList<CurrentInstrumentRawDataReportDto> rawFinancialsList = _data.GetRawFinancialsByInstrumentId(instrumentId);
            return ValueTask.FromResult((Result.SUCCESS, rawFinancialsList));
        }
    }

    public ValueTask<Result> UpdateRawInstrumentReports(RawFinancialsDelta rawFinancialsDelta, CancellationToken ct) {
        lock (_data) {
            _data.UpdateInstrumentReports(rawFinancialsDelta);
            return ValueTask.FromResult(Result.SUCCESS);
        }
    }

    public ValueTask<Result> UpdateInstrumentScrapeResult(long instrumentId, DateTimeOffset lastScrapedDate, string? sector, string? industry, CancellationToken ct) {
        // No-op for the in-memory backend; only the Postgres implementation persists this.
        return ValueTask.FromResult(Result.SUCCESS);
    }

    public ValueTask<Result<PagedInstrumentInfoDto>> GetInstrumentsWithNoRawReports(string exchange, int pageNumber, int pageSize, CancellationToken ct) {
        var emptyResult = PagedInstrumentInfoDto.WithPageNumberAndSizeOnly(pageNumber, pageSize);
        return ValueTask.FromResult(new Result<PagedInstrumentInfoDto>(true, string.Empty, emptyResult));
    }

    #endregion

    #region Data Requests

    public ValueTask<Result<IReadOnlyList<ProcessedFullInstrumentReportDto>>> GetProcessedStockDataByExchange(string exchange, CancellationToken ct) {
        lock (_data) {
            IReadOnlyList<ProcessedFullInstrumentReportDto> processedInstrumentReports = _data.GetProcessedStockDataByExchange(exchange);
            return ValueTask.FromResult(new Result<IReadOnlyList<ProcessedFullInstrumentReportDto>>(true, string.Empty, processedInstrumentReports));
        }
    }

    public ValueTask<Result<ProcessedFullInstrumentReportDto>> GetProcessedStockDataByExchangeAndSymbol(string exchange, string instrumentSymbol, CancellationToken ct) {
        lock (_data) {
            ProcessedFullInstrumentReportDto? processedInstrumentReport = _data.GetProcessedStockDataByExchangeAndSymbol(exchange, instrumentSymbol);
        }
        return ValueTask.FromResult(new Result<ProcessedFullInstrumentReportDto>(true, string.Empty, null));
    }

    #endregion

    #region Dashboard

    public ValueTask<(Result, DashboardStatsDto?)> GetDashboardStats(CancellationToken ct) {
        lock (_data) {
            DashboardStatsDto dto = _data.GetDashboardStats();
            return ValueTask.FromResult<(Result, DashboardStatsDto?)>((Result.SUCCESS, dto));
        }
    }

    #endregion

    #region Service State

    public ValueTask<(Result, bool)> GetCommonServiceState(string serviceName, CancellationToken ct) {
        lock (_data) {
            bool isPaused = _data.GetCommonServiceState(serviceName);
            return ValueTask.FromResult((Result.SUCCESS, isPaused));
        }
    }

    public ValueTask<Result> PersistCommonServiceState(bool isPaused, string serviceName, CancellationToken ct) {
        lock (_data) {
            _data.SetCommonServiceState(isPaused, serviceName);
        }
        return ValueTask.FromResult(Result.SUCCESS);
    }

    #endregion
}
