using System;
using System.Collections.Generic;
using Npgsql;
using NpgsqlTypes;

namespace dbm_persistence;

/// <summary>
/// After a successful scrape: stamps last_scraped_date, and stores TMX's sector and industry (V5). A scrape without
/// them keeps the stored values. When they change (a first classification included), the instrument is queued for a
/// rebuild (a RawDataChanged event, unless one is already pending), because the financial group is stored with the
/// shared core's figures (Shared Scoring LLD 14.1, T6b). One statement: the update and the event go together.
/// </summary>
internal sealed class UpdateInstrumentScrapeResultStmt : NonQueryDbStmtBase {
    private const string sql = "WITH previous AS ("
        + " SELECT instrument_id, sector, industry FROM instruments WHERE instrument_id = @instrument_id FOR UPDATE),"
        + " updated AS ("
        + " UPDATE instruments i SET last_scraped_date = @last_scraped_date,"
        + " sector = COALESCE(@sector, i.sector), industry = COALESCE(@industry, i.industry)"
        + " FROM previous p WHERE i.instrument_id = p.instrument_id"
        + " RETURNING i.instrument_id, i.sector IS DISTINCT FROM p.sector OR i.industry IS DISTINCT FROM p.industry AS reclassified)"
        + " INSERT INTO instrument_events (instrument_id, event_date, event_type, is_processed)"
        + " SELECT u.instrument_id, @last_scraped_date, 4, FALSE FROM updated u"
        + " WHERE u.reclassified AND NOT EXISTS (SELECT 1 FROM instrument_events e"
        + " WHERE e.instrument_id = u.instrument_id AND e.event_type = 4 AND NOT e.is_processed)";

    private readonly long _instrumentId;
    private readonly DateTime _lastScrapedDate;
    private readonly string? _sector;
    private readonly string? _industry;

    public UpdateInstrumentScrapeResultStmt(long instrumentId, DateTime lastScrapedDate, string? sector, string? industry)
        : base(sql, nameof(UpdateInstrumentScrapeResultStmt)) {
        _instrumentId = instrumentId;
        _lastScrapedDate = lastScrapedDate;
        _sector = sector;
        _industry = industry;
    }

    protected override IReadOnlyCollection<NpgsqlParameter> GetBoundParameters() {
        return new NpgsqlParameter[] {
            new NpgsqlParameter<long>("instrument_id", _instrumentId),
            new NpgsqlParameter<DateTime>("last_scraped_date", _lastScrapedDate),
            new NpgsqlParameter("sector", NpgsqlDbType.Varchar) { Value = (object?)_sector ?? DBNull.Value },
            new NpgsqlParameter("industry", NpgsqlDbType.Varchar) { Value = (object?)_industry ?? DBNull.Value },
        };
    }
}
