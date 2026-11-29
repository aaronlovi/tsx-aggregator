using System;
using System.Threading;
using System.Threading.Tasks;
using tsx_aggregator.shared;
using Xunit;
using static tsx_aggregator.shared.Constants;

namespace tsx_aggregator.tests;

/// <summary>
/// A scrape that changes an instrument's TMX sector or industry queues it for a rebuild (Shared Scoring LLD 14.1, T6b):
/// the financial group is stored with the core's figures, so stored figures would keep the old group.
/// </summary>
public sealed class InstrumentClassificationRequeueSqlTests(PostgresTestDatabase db) : IClassFixture<PostgresTestDatabase> {
    private static readonly DateTimeOffset Scraped = new(2026, 11, 29, 17, 0, 0, TimeSpan.Zero);

    private async Task<long> PendingRebuilds(long instrumentId) =>
        (long)(await db.Scalar("SELECT count(*) FROM instrument_events WHERE instrument_id = @id AND event_type = 4 AND NOT is_processed",
            ("id", instrumentId)))!;

    private async Task Scrape(long instrumentId, string? sector, string? industry) {
        Result res = await db.Dbm.UpdateInstrumentScrapeResult(instrumentId, Scraped, sector, industry, CancellationToken.None);
        Assert.True(res.Success, res.ErrMsg);
    }

    [PostgresTheory]
    [InlineData("Finance", "Insurance")] // the industry changes: Bank -> Insurer
    [InlineData("Industrials", "Banking")] // the sector changes
    public async Task UpdateInstrumentScrapeResult_WhenTheClassificationChanges_QueuesOneRebuild(string sector, string industry) {
        await SqlTestRows.ClearAll(db);
        await SqlTestRows.AddInstrument(db, 1, "RY", sector: "Finance", industry: "Banking");
        await SqlTestRows.AddInstrument(db, 2, "TD", sector: "Finance", industry: "Banking");

        await Scrape(1, sector, industry);

        Assert.Equal(1, await PendingRebuilds(1));
        Assert.Equal(0, await PendingRebuilds(2));
    }

    [PostgresTheory]
    [InlineData("Finance", "Banking")]
    [InlineData("Finance", null)] // only the sector arrives: a change from none all the same
    [InlineData(null, "Banking")]
    public async Task UpdateInstrumentScrapeResult_WhenTheFirstClassificationArrives_QueuesARebuild(string? sector, string? industry) {
        await SqlTestRows.ClearAll(db);
        await SqlTestRows.AddInstrument(db, 1, "RY");

        await Scrape(1, sector, industry);

        Assert.Equal(1, await PendingRebuilds(1));
    }

    [PostgresTheory]
    [InlineData("Finance", "Banking")] // the same classification
    [InlineData(null, null)]           // a scrape without one keeps the stored classification
    public async Task UpdateInstrumentScrapeResult_WhenTheClassificationStaysTheSame_QueuesNothing(string? sector, string? industry) {
        await SqlTestRows.ClearAll(db);
        await SqlTestRows.AddInstrument(db, 1, "RY", sector: "Finance", industry: "Banking");

        await Scrape(1, sector, industry);

        Assert.Equal(0, await PendingRebuilds(1));
    }

    [PostgresFact]
    public async Task UpdateInstrumentScrapeResult_WhenARebuildIsAlreadyPending_QueuesNoSecond() {
        // The scrape's own raw-data change usually queued one just before.
        await SqlTestRows.ClearAll(db);
        await SqlTestRows.AddInstrument(db, 1, "RY", sector: "Finance", industry: "Banking");
        await SqlTestRows.AddEvent(db, 1, Scraped.UtcDateTime.AddMinutes(-1), CompanyEventTypes.RawDataChanged);

        await Scrape(1, "Finance", "Insurance");

        Assert.Equal(1, await PendingRebuilds(1));
    }
}
