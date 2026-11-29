using System;
using System.Collections.Generic;
using System.Text.Json;
using InnoAndLogic.Scoring.Data.Fx;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Options;
using Microsoft.Extensions.Logging.Abstractions;
using tsx_aggregator.models;

namespace tsx_ops.Snapshots;

internal enum SnapshotSourceKind {
    /// <summary>Recompute each report from raw data with the current code, as the Aggregator would.</summary>
    Raw,

    /// <summary>Read the reports the Aggregator stored in processed_instrument_reports.</summary>
    Processed,
}

/// <summary>
/// Builds snapshot rows from loaded data, scored by the shared core (Shared Scoring LLD 14.1, T8b1). No database access, so
/// it can be unit tested; the command reads the rates for <see cref="RateCurrencies"/> in its transaction.
/// </summary>
internal static class SnapshotBuilder {
    public const string StatusNoProcessedReport = "no-processed-report";

    /// <summary>Followed by the core's error code when it rejected a raw source's input (Aggregate).</summary>
    public const string StatusRejectedPrefix = "rejected:";

    /// <summary>The currencies whose rates a snapshot reads: every series the FX service stores, and CAD.</summary>
    public static readonly IReadOnlyList<string> RateCurrencies = [FxSources.PivotCurrency, .. FxRateRefresher.DefaultCurrencies];

    /// <summary>The Aggregator's rules (its ScoringRules), so a raw snapshot computes the figures it would store.</summary>
    private static readonly AggregationRules AggregatorRules = new();

    public static Snapshot FromRaw(
        IEnumerable<SnapshotInstrument> instruments,
        IReadOnlyDictionary<long, List<CurrentInstrumentRawDataReportDto>> rawReports,
        SnapshotScoring scoring) {

        return Build(instruments, instrument => {
            // Same steps as Aggregator.ProcessCompanyDataChangedEvent. Its per-company warnings (missing
            // properties) are expected noise here, so they are discarded.
            var builder = new CompanyReportBuilder(
                instrument.InstrumentSymbol, instrument.InstrumentName, instrument.Exchange, instrument.NumShares, NullLogger.Instance);
            if (rawReports.TryGetValue(instrument.InstrumentId, out List<CurrentInstrumentRawDataReportDto>? reports)) {
                foreach (CurrentInstrumentRawDataReportDto report in reports)
                    _ = builder.AddRawReport(report);
            }
            CompanyReport companyReport = builder.Build();
            Result<CompanyFigures> figures = ScoringInputAdapter.BuildFigures(
                companyReport, instrument.InstrumentSymbol, instrument.Sector, instrument.Industry, AggregatorRules);
            return figures.IsSuccess
                ? SnapshotRowBuilder.Build(instrument, companyReport.CurNumShares, figures.Value!, scoring)
                : SnapshotRowBuilder.BuildUnreadable(instrument, StatusRejectedPrefix + figures.ErrorCode);
        });
    }

    public static Snapshot FromProcessed(
        IEnumerable<SnapshotInstrument> instruments,
        IReadOnlyDictionary<long, string> processedReports,
        SnapshotScoring scoring) {

        return Build(instruments, instrument => {
            if (!processedReports.TryGetValue(instrument.InstrumentId, out string? json))
                return SnapshotRowBuilder.BuildUnreadable(instrument, StatusNoProcessedReport);

            // Same parsing as the API path (the share count); an exception here is what makes the API drop the company.
            if (!ProcessedReportFields.TryParse(json, out ProcessedReportFields? fields))
                return SnapshotRowBuilder.BuildUnreadable(instrument, SnapshotRowBuilder.StatusInvalid);
            return CompanyReport.ReadScoringFigures(json) is CompanyFigures figures
                ? SnapshotRowBuilder.Build(instrument, fields.CurNumShares, figures, scoring)
                : SnapshotRowBuilder.BuildUnreadable(instrument, SnapshotRowBuilder.StatusRebuilding);
        });
    }

    private static Snapshot Build(IEnumerable<SnapshotInstrument> instruments, Func<SnapshotInstrument, Dictionary<string, string>> buildRow) {
        var sorted = new List<SnapshotInstrument>(instruments);
        sorted.Sort(static (a, b) => {
            int bySymbol = string.CompareOrdinal(a.InstrumentSymbol, b.InstrumentSymbol);
            return bySymbol != 0 ? bySymbol : a.InstrumentId.CompareTo(b.InstrumentId);
        });
        var rows = new List<IReadOnlyDictionary<string, string>>(sorted.Count);
        foreach (SnapshotInstrument instrument in sorted)
            rows.Add(BuildRow(instrument, buildRow));

        return new Snapshot(SnapshotRowBuilder.Columns, rows);
    }

    private static Dictionary<string, string> BuildRow(SnapshotInstrument instrument, Func<SnapshotInstrument, Dictionary<string, string>> buildRow) {
        try {
            return buildRow(instrument);
        } catch (Exception ex) when (ex is OverflowException or JsonException or FormatException) {
            return SnapshotRowBuilder.BuildUnreadable(instrument, "error:" + ex.GetType().Name);
        }
    }
}
