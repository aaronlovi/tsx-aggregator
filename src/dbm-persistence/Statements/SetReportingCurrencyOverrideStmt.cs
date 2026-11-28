using System;
using System.Collections.Generic;
using Npgsql;
using NpgsqlTypes;

namespace dbm_persistence;

/// <summary>
/// Sets an instrument's reporting-currency override (X1): obsoletes the current one, if any, and inserts the new one.
/// With a null currency it only obsoletes: the override is cleared. One batch, so one implicit transaction.
/// </summary>
internal sealed class SetReportingCurrencyOverrideStmt : NonQueryDbStmtBase {
    private const string ObsoleteSql = "UPDATE reporting_currency_overrides SET obsoleted_date = @now"
        + " WHERE instrument_id = @instrument_id AND obsoleted_date IS NULL";
    private const string InsertSql = "INSERT INTO reporting_currency_overrides (instrument_id, currency, reason, created_date)"
        + " VALUES (@instrument_id, @currency, @reason, @now)";

    private readonly long _instrumentId;
    private readonly string? _currency;
    private readonly string _reason;
    private readonly DateTime _now;

    public SetReportingCurrencyOverrideStmt(long instrumentId, string? currency, string reason, DateTime now)
        : base(currency is null ? ObsoleteSql : ObsoleteSql + "; " + InsertSql, nameof(SetReportingCurrencyOverrideStmt)) {
        _instrumentId = instrumentId;
        _currency = currency;
        _reason = reason;
        _now = now;
    }

    protected override IReadOnlyCollection<NpgsqlParameter> GetBoundParameters() {
        var parameters = new List<NpgsqlParameter> {
            new NpgsqlParameter<long>("instrument_id", _instrumentId),
            new NpgsqlParameter<DateTime>("now", _now),
        };
        if (_currency is not null) {
            parameters.Add(new NpgsqlParameter("currency", NpgsqlDbType.Char) { Value = _currency });
            parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Varchar) { Value = _reason });
        }
        return parameters;
    }
}
