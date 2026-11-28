using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using tsx_aggregator.models;
using tsx_aggregator.shared;
using tsx_ops.Db;
using tsx_ops.Snapshots;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// reporting_currency_overrides against real PostgreSQL (X1): set, replace, clear, and read with the processed reports
/// the web API serves and with tsx-ops snapshots.
/// </summary>
public sealed class ReportingCurrencyOverrideSqlTests(PostgresTestDatabase db) : IClassFixture<PostgresTestDatabase> {
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 17, 0, 0, TimeSpan.Zero);

    private async Task Setup() {
        await SqlTestRows.ClearAll(db);
        await SqlTestRows.AddInstrument(db, 1, "HMMC");
        await SqlTestRows.AddInstrument(db, 2, "RY");
    }

    private async Task<IReadOnlyList<ReportingCurrencyOverrideDto>> Overrides() {
        (Result res, IReadOnlyList<ReportingCurrencyOverrideDto> overrides) = await db.Dbm.GetReportingCurrencyOverrides(CancellationToken.None);
        res.Success.Should().BeTrue(res.ErrMsg);
        return overrides;
    }

    [PostgresFact]
    public async Task Set_IsRead() {
        await Setup();

        Result res = await db.Dbm.SetReportingCurrencyOverride(1, "USD", "USD since 2025-12-31", Now, CancellationToken.None);

        res.Success.Should().BeTrue(res.ErrMsg);
        (await Overrides()).Should().Equal(new ReportingCurrencyOverrideDto(1, "HMMC", "USD", "USD since 2025-12-31", Now));
    }

    [PostgresFact]
    public async Task SetAgain_ReplacesIt_AndKeepsTheOldRowObsoleted() {
        await Setup();
        _ = await db.Dbm.SetReportingCurrencyOverride(1, "USD", "first", Now, CancellationToken.None);

        Result res = await db.Dbm.SetReportingCurrencyOverride(1, "AUD", "second", Now.AddHours(1), CancellationToken.None);

        res.Success.Should().BeTrue(res.ErrMsg);
        (await Overrides()).Single().Should().Be(new ReportingCurrencyOverrideDto(1, "HMMC", "AUD", "second", Now.AddHours(1)));
        (await db.Scalar("SELECT COUNT(*) FROM reporting_currency_overrides WHERE obsoleted_date IS NOT NULL")).Should().Be(1L);
    }

    [PostgresFact]
    public async Task Clear_ObsoletesIt() {
        await Setup();
        _ = await db.Dbm.SetReportingCurrencyOverride(1, "USD", "first", Now, CancellationToken.None);

        Result res = await db.Dbm.SetReportingCurrencyOverride(1, null, string.Empty, Now.AddHours(1), CancellationToken.None);

        res.Success.Should().BeTrue(res.ErrMsg);
        (await Overrides()).Should().BeEmpty();
        (await db.Scalar("SELECT COUNT(*) FROM reporting_currency_overrides")).Should().Be(1L, "rows are obsoleted, not deleted");
    }

    [PostgresFact]
    public async Task ACurrencyThatIsNotAnIsoCode_IsRejected() {
        await Setup();

        Result res = await db.Dbm.SetReportingCurrencyOverride(1, "usd", "lower case", Now, CancellationToken.None);

        res.Success.Should().BeFalse();
        (await Overrides()).Should().BeEmpty();
    }

    [PostgresFact]
    public async Task ProcessedReports_CarryTheOverride() {
        await Setup();
        await SqlTestRows.AddProcessedReport(db, 1, "{}", Now.UtcDateTime);
        await SqlTestRows.AddProcessedReport(db, 2, "{}", Now.UtcDateTime);
        await SqlTestRows.AddRawReport(db, 11, 1, Constants.ReportTypes.CashFlow, Constants.ReportPeriodTypes.Annual, new DateOnly(2025, 12, 31));
        await SqlTestRows.AddRawReport(db, 12, 1, Constants.ReportTypes.CashFlow, Constants.ReportPeriodTypes.Annual, new DateOnly(2024, 12, 31));
        await SqlTestRows.AddRawReport(db, 21, 2, Constants.ReportTypes.CashFlow, Constants.ReportPeriodTypes.Annual, new DateOnly(2025, 10, 31));
        _ = await db.Dbm.SetReportingCurrencyOverride(1, "AUD", "obsoleted", Now.AddHours(-1), CancellationToken.None);
        _ = await db.Dbm.SetReportingCurrencyOverride(1, "USD", "current", Now, CancellationToken.None);

        Result<IReadOnlyList<ProcessedFullInstrumentReportDto>> res =
            await db.Dbm.GetProcessedStockDataByExchange(Constants.TsxExchange, CancellationToken.None);

        res.Success.Should().BeTrue(res.ErrMsg);
        IReadOnlyList<ProcessedFullInstrumentReportDto> rows = res.Data!;
        rows.Single(r => r.InstrumentSymbol == "HMMC").ReportingCurrencyOverride.Should().Be("USD");
        rows.Single(r => r.InstrumentSymbol == "HMMC").NumAnnualCashFlowReports.Should().Be(2, "the join must not multiply the count");
        rows.Single(r => r.InstrumentSymbol == "RY").ReportingCurrencyOverride.Should().BeNull();
    }

    [PostgresFact]
    public async Task Snapshot_ReadsTheOverride() {
        await Setup();
        await SqlTestRows.AddPrice(db, 1, 10m, 1_000_000);
        await SqlTestRows.AddRawReport(db, 11, 1, Constants.ReportTypes.CashFlow, Constants.ReportPeriodTypes.Annual, new DateOnly(2025, 12, 31));
        _ = await db.Dbm.SetReportingCurrencyOverride(1, "USD", "current", Now, CancellationToken.None);

        List<SnapshotInstrument> instruments = await OpsDb.RunReadOnlyAsync(db.ConnectionString, 30,
            SnapshotSource.LoadInstrumentsAsync, CancellationToken.None);

        instruments.Single().ReportingCurrencyOverride.Should().Be("USD");
    }
}
