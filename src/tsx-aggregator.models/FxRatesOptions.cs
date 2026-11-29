using System.ComponentModel.DataAnnotations;

namespace tsx_aggregator.models;

/// <summary>
/// The FX rate service (Shared Scoring LLD 14.1, T3b): how often it fetches the recent Bank of Canada rates (Frankfurter
/// when the Bank of Canada fails) into <c>scoring_shared.fx_rates</c>, and how far back each fetch reaches. The backfill
/// from 2021-09 is tsx-ops's <c>fx-refresh</c>.
/// </summary>
public sealed class FxRatesOptions {
    public const string FxRates = "FxRates";

    /// <summary>Hours between fetches; the first runs at start-up.</summary>
    [Range(1, 168)]
    public int RefreshIntervalHours { get; set; } = 6;

    /// <summary>Days before today each fetch covers, so a missed day or a late publication is picked up (stored rates are kept).</summary>
    [Range(1, 60)]
    public int LookbackDays { get; set; } = 10;

    /// <summary>Timeout of one HTTP request to a rate source.</summary>
    [Range(5, 300)]
    public int HttpTimeoutSeconds { get; set; } = 30;
}
