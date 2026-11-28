using System;
using System.Collections.Generic;
using Npgsql;
using tsx_aggregator.models;
using tsx_aggregator.shared;

namespace dbm_persistence;

/// <summary>The current reporting-currency overrides of listed instruments, by symbol (X1).</summary>
internal sealed class GetReportingCurrencyOverridesStmt : QueryDbStmtBase {
    private const string sql = "SELECT o.instrument_id, i.instrument_symbol, o.currency, o.reason, o.created_date"
        + " FROM reporting_currency_overrides o JOIN instruments i ON i.instrument_id = o.instrument_id"
        + " WHERE o.obsoleted_date IS NULL AND i.obsoleted_date IS NULL"
        + " ORDER BY i.instrument_symbol";

    private readonly List<ReportingCurrencyOverrideDto> _overrides;

    public GetReportingCurrencyOverridesStmt() : base(sql, nameof(GetReportingCurrencyOverridesStmt)) => _overrides = [];

    public IReadOnlyList<ReportingCurrencyOverrideDto> Overrides => _overrides;

    protected override void ClearResults() => _overrides.Clear();

    protected override IReadOnlyCollection<NpgsqlParameter> GetBoundParameters() => [];

    protected override bool ProcessCurrentRow(NpgsqlDataReader reader) {
        _overrides.Add(new ReportingCurrencyOverrideDto(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetDateTime(4).EnsureUtc()));
        return true;
    }
}
