using System;

namespace tsx_aggregator.models;

/// <summary>A year's economic earnings and average common equity as V5 computes them.</summary>
/// <param name="Economic">Economic earnings before sale gains; null = none (NA's takeover year).</param>
/// <param name="AverageEquity">Average common equity of the opening and closing sheets, preferred shares in both left out.</param>
/// <param name="Guarded">True when a guard set <paramref name="Economic"/>: the share counts (GSY) or the takeover (NA).</param>
internal sealed record EconomicEarningsResult(decimal? Economic, decimal AverageEquity, bool Guarded);

/// <summary>A year whose economic earnings a V5 guard set, for the shared core's W-14 override.</summary>
/// <param name="Economic">The guard's economic earnings before sale gains; null = none for the year.</param>
/// <param name="AociChange">The year's change in AOCI (closing less opening), 0 unless both sheets report it.</param>
internal sealed record EconomicEarningsGuard(decimal? Economic, decimal AociChange);
