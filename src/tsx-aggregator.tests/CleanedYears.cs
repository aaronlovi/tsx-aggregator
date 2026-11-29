using System.Collections.Generic;
using System.Linq;
using tsx_aggregator.models;

namespace tsx_aggregator.tests;

/// <summary>
/// Probes of the cleaned annual years a processed <see cref="CompanyReport"/> hands the shared core's adapter
/// (<c>AnnualCashFlowItems</c>, after V8–V12b and the capex rules). tsx's own averages went in T11 (the core averages
/// now, over its window); these keep their definitions so the data-cleaning tests can still see what the cleaning did.
/// </summary>
internal static class CleanedYears {
    /// <summary>The kept years' net cash flow, averaged over the years that count for it (V9); null with none.</summary>
    internal static decimal? AverageNetCashFlow(CompanyReport report) =>
        Average(report, item => item.IsUsableForNetCashFlow, item => item.NetCashFlow);

    /// <summary>Dividends averaged over the same years as <see cref="AverageNetCashFlow"/>; null with none.</summary>
    internal static decimal? AverageDividendsPaid(CompanyReport report) =>
        Average(report, item => item.IsUsableForNetCashFlow, item => item.DividendsPaid);

    /// <summary>Owner earnings averaged over the years that count for them (V8, decision 15); null with none.</summary>
    internal static decimal? AverageOwnerEarnings(CompanyReport report) =>
        Average(report, item => item.IsUsableForOwnerEarnings, item => item.OwnerEarnings);

    /// <summary>How many annual cash-flow statements count as years (V12, V12b).</summary>
    internal static int Count(CompanyReport report) => report.AnnualCashFlowItems.Count;

    /// <summary>The kept years' dates, oldest first.</summary>
    internal static IReadOnlyList<System.DateOnly> Dates(CompanyReport report) => [.. report.AnnualCashFlowItems.Keys];

    /// <summary>The newest kept year's owner earnings; null without years or when it doesn't count for them.</summary>
    internal static decimal? NewestOwnerEarnings(CompanyReport report) =>
        report.AnnualCashFlowItems.Count == 0 || !report.AnnualCashFlowItems.Values.Last().IsUsableForOwnerEarnings
            ? null : report.AnnualCashFlowItems.Values.Last().OwnerEarnings;

    private static decimal? Average(CompanyReport report, System.Func<CashFlowItem, bool> counts, System.Func<CashFlowItem, decimal> valueOf) {
        List<CashFlowItem> items = [.. report.AnnualCashFlowItems.Values.Where(counts)];
        return items.Count == 0 ? null : items.Sum(valueOf) / items.Count;
    }
}
