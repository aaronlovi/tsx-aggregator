using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace tsx_aggregator.models;

public record TopScoreCompany(
    string InstrumentSymbol,
    string CompanyName,
    decimal PricePerShare,
    decimal? MaxPrice,
    decimal? PercentageUpside,
    decimal? CurMarketCap,
    decimal? EstReturnCashFlow,
    decimal? EstReturnOwnerEarnings,
    int OverallScore,
    int NotAvailableCount = 0) : IComparable<TopScoreCompany> {

    public int CompareTo(TopScoreCompany? other) {
        if (other is null)
            return 1;
        return string.Compare(InstrumentSymbol, other.InstrumentSymbol, StringComparison.OrdinalIgnoreCase);
    }

    // Equality based on InstrumentSymbol only, so diff comparison ignores changing financial data
    public virtual bool Equals(TopScoreCompany? other) {
        if (other is null)
            return false;
        return string.Equals(InstrumentSymbol, other.InstrumentSymbol, StringComparison.OrdinalIgnoreCase);
    }

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(InstrumentSymbol);
}

public record TopScoreDiff(
    IReadOnlyList<TopScoreCompany> PreviousList,
    IReadOnlyList<TopScoreCompany> NewList,
    IReadOnlyList<TopScoreCompany> Added,
    IReadOnlyList<TopScoreCompany> Removed);

/// <summary>The top-score list of one alert cycle.</summary>
/// <param name="Companies">The top-score companies, by symbol.</param>
/// <param name="CarriedForward">Symbols kept from the previous list because the core didn't score them this time (rebuilding, failed).</param>
public record TopScoreList(IReadOnlyList<TopScoreCompany> Companies, IReadOnlyList<string> CarriedForward);

public static class TopScoreDiffComputer {

    /// <summary>The top-score companies (scored, 14+, not stale; the core judged staleness at its scoring date).</summary>
    public static IReadOnlyList<TopScoreCompany> ComputeTopScoreList(IReadOnlyList<CompanyFullDetailReport> reports) =>
        ComputeTopScoreList(reports, []).Companies;

    /// <summary>
    /// The top-score companies, plus each company on <paramref name="previous"/> that the core didn't score this time
    /// (rebuilding during a requeue, or failed), kept as it was: not scored is not a verdict, so the alert reports no
    /// change for it (T8b).
    /// </summary>
    public static TopScoreList ComputeTopScoreList(IReadOnlyList<CompanyFullDetailReport> reports, IReadOnlyList<TopScoreCompany> previous) {
        var previousBySymbol = new Dictionary<string, TopScoreCompany>(StringComparer.OrdinalIgnoreCase);
        foreach (TopScoreCompany company in previous)
            previousBySymbol[company.InstrumentSymbol] = company;

        var companies = new List<TopScoreCompany>();
        var carriedForward = new List<string>();
        foreach (CompanyFullDetailReport report in reports) {
            if (report.IsTopScore) {
                companies.Add(new TopScoreCompany(
                    report.InstrumentSymbol,
                    report.CompanyName,
                    report.PricePerShare,
                    report.MaxPrice,
                    report.PercentageUpside,
                    report.CurMarketCap,
                    report.EstimatedNextYearTotalReturnPercentage_FromCashFlow,
                    report.EstimatedNextYearTotalReturnPercentage_FromOwnerEarnings,
                    report.OverallScore,
                    report.NotAvailableCount));
            } else if (report.ScoringState != ReportScoringState.Scored && previousBySymbol.TryGetValue(report.InstrumentSymbol, out TopScoreCompany? kept)) {
                companies.Add(kept);
                carriedForward.Add(kept.InstrumentSymbol);
            }
        }
        companies.Sort();
        return new TopScoreList(companies, carriedForward);
    }

    public static TopScoreDiff? ComputeDiff(IReadOnlyList<TopScoreCompany> previous, IReadOnlyList<TopScoreCompany> current) {
        var previousSet = new HashSet<TopScoreCompany>(previous);
        var currentSet = new HashSet<TopScoreCompany>(current);

        var added = current.Where(c => !previousSet.Contains(c)).OrderBy(c => c).ToList();
        var removed = previous.Where(c => !currentSet.Contains(c)).OrderBy(c => c).ToList();

        if (added.Count == 0 && removed.Count == 0)
            return null;

        return new TopScoreDiff(previous, current, added, removed);
    }

    public static string FormatAlertSubject(TopScoreDiff diff) {
        return $"TSX Top-Score Alert: {diff.Added.Count} added, {diff.Removed.Count} removed";
    }

    public static string FormatAlertBody(TopScoreDiff diff) {
        var sb = new StringBuilder();

        _ = sb.AppendLine("Top-Score Companies Changed")
              .AppendLine("==========================")
              .AppendLine()
              .AppendLine($"New List ({diff.NewList.Count} {(diff.NewList.Count == 1 ? "company" : "companies")}):");

        foreach (var company in diff.NewList)
            _ = sb.AppendLine($"  - {company.InstrumentSymbol} ({company.CompanyName})");

        _ = sb.AppendLine()
              .AppendLine($"Previous List ({diff.PreviousList.Count} {(diff.PreviousList.Count == 1 ? "company" : "companies")}):");

        foreach (var company in diff.PreviousList)
            _ = sb.AppendLine($"  - {company.InstrumentSymbol} ({company.CompanyName})");

        _ = sb.AppendLine()
              .AppendLine($"Added ({diff.Added.Count}):");

        foreach (var company in diff.Added)
            _ = sb.AppendLine($"  + {company.InstrumentSymbol} ({company.CompanyName})");

        _ = sb.AppendLine()
              .AppendLine($"Removed ({diff.Removed.Count}):");

        foreach (var company in diff.Removed)
            _ = sb.AppendLine($"  - {company.InstrumentSymbol} ({company.CompanyName})");

        return sb.ToString();
    }

    public static string FormatAlertBodyHtml(TopScoreDiff diff) {
        var addedSet = new HashSet<string>(diff.Added.Select(c => c.InstrumentSymbol), StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();

        _ = sb.AppendLine("<!DOCTYPE html>")
              .AppendLine("<html><head><meta charset=\"utf-8\"></head>")
              .AppendLine("<body style=\"font-family:Arial,Helvetica,sans-serif;color:#333;margin:0;padding:20px;\">");

        // Header
        _ = sb.AppendLine("<h2 style=\"color:#1a1a1a;margin-bottom:4px;\">Top-Score Companies Changed</h2>")
              .AppendLine($"<p style=\"font-size:16px;\"><strong>{diff.Added.Count}</strong> added, <strong>{diff.Removed.Count}</strong> removed</p>");

        // Added tickers
        if (diff.Added.Count > 0) {
            _ = sb.AppendLine("<h3 style=\"color:#2e7d32;\">Added</h3><ul style=\"list-style:none;padding-left:0;\">");
            foreach (var c in diff.Added)
                _ = sb.AppendLine($"<li style=\"color:#2e7d32;padding:2px 0;\">+ {Esc(c.InstrumentSymbol)} ({Esc(c.CompanyName)})</li>");
            _ = sb.AppendLine("</ul>");
        }

        // Removed tickers
        if (diff.Removed.Count > 0) {
            _ = sb.AppendLine("<h3 style=\"color:#c62828;\">Removed</h3><ul style=\"list-style:none;padding-left:0;\">");
            foreach (var c in diff.Removed)
                _ = sb.AppendLine($"<li style=\"color:#c62828;padding:2px 0;\">- {Esc(c.InstrumentSymbol)} ({Esc(c.CompanyName)})</li>");
            _ = sb.AppendLine("</ul>");
        }

        // Current list table (sorted by avg estimated return descending, matching top companies view)
        var sortedNewList = SortByAvgReturn(diff.NewList);
        _ = sb.AppendLine($"<h3>Current List ({diff.NewList.Count} {(diff.NewList.Count == 1 ? "company" : "companies")})</h3>");
        AppendCompanyTable(sb, sortedNewList, addedSet);

        // Previous list table
        var sortedPreviousList = SortByAvgReturn(diff.PreviousList);
        _ = sb.AppendLine($"<h3>Previous List ({diff.PreviousList.Count} {(diff.PreviousList.Count == 1 ? "company" : "companies")})</h3>");
        AppendCompanyTable(sb, sortedPreviousList, null);

        _ = sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    private static List<TopScoreCompany> SortByAvgReturn(IReadOnlyList<TopScoreCompany> companies) {
        var sorted = new List<TopScoreCompany>(companies);
        sorted.Sort((a, b) => {
            int scoreCompare = b.OverallScore.CompareTo(a.OverallScore);
            if (scoreCompare != 0)
                return scoreCompare;
            // A null return sorts last.
            decimal? aAvg = (a.EstReturnCashFlow + a.EstReturnOwnerEarnings) / 2M;
            decimal? bAvg = (b.EstReturnCashFlow + b.EstReturnOwnerEarnings) / 2M;
            return (aAvg, bAvg) switch {
                (null, null) => 0,
                (null, _) => 1,
                (_, null) => -1,
                ({ } x, { } y) => y.CompareTo(x),
            };
        });
        return sorted;
    }

    private static void AppendCompanyTable(StringBuilder sb, IReadOnlyList<TopScoreCompany> companies, HashSet<string>? highlightSymbols) {
        const string tableCss = "border-collapse:collapse;width:100%;font-size:14px;";
        const string thCss = "background:#f5f5f5;border:1px solid #ddd;padding:8px 12px;text-align:left;white-space:nowrap;";
        const string tdCss = "border:1px solid #ddd;padding:6px 12px;";
        const string tdRightCss = "border:1px solid #ddd;padding:6px 12px;text-align:right;";

        _ = sb.AppendLine($"<table style=\"{tableCss}\"><thead><tr>")
              .AppendLine($"<th style=\"{thCss}\">Symbol</th>")
              .AppendLine($"<th style=\"{thCss}\">Company Name</th>")
              .AppendLine($"<th style=\"{thCss}text-align:right;\">Price</th>")
              .AppendLine($"<th style=\"{thCss}text-align:right;\">Max Buy Price</th>")
              .AppendLine($"<th style=\"{thCss}text-align:right;\">% Upside</th>")
              .AppendLine($"<th style=\"{thCss}text-align:right;\">Market Cap</th>")
              .AppendLine($"<th style=\"{thCss}text-align:right;\">Est. Return (CF)</th>")
              .AppendLine($"<th style=\"{thCss}text-align:right;\">Est. Return (OE)</th>")
              .AppendLine($"<th style=\"{thCss}text-align:right;\">Score</th>")
              .AppendLine("</tr></thead><tbody>");

        foreach (var c in companies) {
            bool isAdded = highlightSymbols is not null && highlightSymbols.Contains(c.InstrumentSymbol);
            string scoreBg = c.OverallScore switch {
                16 => "background:#e1f2f3;",
                15 => "background:#ffe5ad;",
                14 => "background:#fcebee;",
                _ => ""
            };
            string addedBorder = isAdded ? "border-left:4px solid #2e7d32;" : "";
            string rowStyle = (scoreBg.Length > 0 || addedBorder.Length > 0)
                ? $" style=\"{scoreBg}{addedBorder}\""
                : "";

            _ = sb.AppendLine($"<tr{rowStyle}>")
                  .AppendLine($"<td style=\"{tdCss}font-weight:bold;\">{Esc(c.InstrumentSymbol)}</td>")
                  .AppendLine($"<td style=\"{tdCss}\">{Esc(c.CompanyName)}</td>")
                  .AppendLine($"<td style=\"{tdRightCss}\">{FmtCurrency(c.PricePerShare)}</td>")
                  .AppendLine($"<td style=\"{tdRightCss}\">{FmtCurrency(c.MaxPrice)}</td>")
                  .AppendLine($"<td style=\"{tdRightCss}\">{FmtPercent(c.PercentageUpside)}</td>")
                  .AppendLine($"<td style=\"{tdRightCss}\">{FmtMarketCap(c.CurMarketCap)}</td>")
                  .AppendLine($"<td style=\"{tdRightCss}\">{FmtPercent(c.EstReturnCashFlow)}</td>")
                  .AppendLine($"<td style=\"{tdRightCss}\">{FmtPercent(c.EstReturnOwnerEarnings)}</td>")
                  .AppendLine($"<td style=\"{tdRightCss}\">{FmtScore(c)}</td>")
                  .AppendLine("</tr>");
        }

        _ = sb.AppendLine("</tbody></table>");
    }

    private static string Esc(string value) {
        return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }

    private static string FmtCurrency(decimal? value) =>
        value?.ToString("C2", CultureInfo.GetCultureInfo("en-CA")) ?? "N/A";

    private static string FmtPercent(decimal? value) =>
        value is decimal v ? v.ToString("F2", CultureInfo.InvariantCulture) + "%" : "N/A";

    private static string FmtMarketCap(decimal? value) =>
        value?.ToString("C0", CultureInfo.GetCultureInfo("en-CA")) ?? "N/A";

    /// <summary>"14" or, when some checks had missing data, "14 (1 n/a)" (decision 22).</summary>
    internal static string FmtScore(TopScoreCompany c) =>
        c.NotAvailableCount > 0 ? $"{c.OverallScore} ({c.NotAvailableCount} n/a)" : $"{c.OverallScore}";
}
