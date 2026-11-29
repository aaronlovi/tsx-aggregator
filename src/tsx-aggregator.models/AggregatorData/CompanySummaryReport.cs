using System;

namespace tsx_aggregator.models;

/// <summary>
/// A row of the company lists (top, bottom, all). The ordinary scorecard's est. returns and ROE are as before; a
/// financial company (V5) also carries the figures its own scorecard judges, which the lists show in their place.
/// </summary>
/// <param name="Scorecard">"Ordinary", "Bank", "Lender", "Insurer" or "Investment"; null when not scored.</param>
/// <param name="FinancialRoeNetIncome">Financial scorecard only: ROE on net income (F-14), as a fraction; null otherwise or when not computed.</param>
/// <param name="FinancialRoeEconomic">Financial scorecard only: ROE on economic earnings (F-15), as a fraction; null otherwise or when not computed.</param>
/// <param name="FinancialEarningsYieldPct">Financial scorecard only: average net income ÷ market cap (F-6), in percent; null otherwise or when not computed.</param>
/// <param name="FinancialLowerEarningsYieldPct">Financial scorecard only: lower earnings ÷ market cap (F-7), in percent; null otherwise or when not computed.</param>
public record CompanySummaryReport(
    string Exchange,
    string InstrumentSymbol,
    string CompanyName,
    decimal PricePerShare,
    decimal? CurMarketCap,
    decimal? EstimatedNextYearTotalReturnPercentage_FromCashFlow,
    decimal? EstimatedNextYearTotalReturnPercentage_FromOwnerEarnings,
    int OverallScore,
    int NotAvailableCount,
    decimal? MaxPrice,
    decimal? PercentageUpside,
    decimal? ReturnOnEquity_FromCashFlow,
    decimal? ReturnOnEquity_FromOwnerEarnings,
    ReportScoringState ScoringState,
    DateTimeOffset? MostRecentAnnualReportDate = null,
    DateTimeOffset? MostRecentQuarterlyReportDate = null,
    DateTimeOffset? LastUpdatedDate = null,
    string? Scorecard = null,
    decimal? FinancialRoeNetIncome = null,
    decimal? FinancialRoeEconomic = null,
    decimal? FinancialEarningsYieldPct = null,
    decimal? FinancialLowerEarningsYieldPct = null) {

    public static CompanySummaryReport FromDetailedReport(CompanyFullDetailReport fullDetailReport) {
        ArgumentNullException.ThrowIfNull(fullDetailReport);
        FinancialScorecard? financial = fullDetailReport.FinancialScorecard;
        string? scorecard = fullDetailReport.ScoringState != ReportScoringState.Scored ? null
            : financial is not null ? financial.Group.ToString()
            : OrdinaryScorecard;
        return new CompanySummaryReport(
            fullDetailReport.Exchange,
            fullDetailReport.InstrumentSymbol,
            fullDetailReport.CompanyName,
            fullDetailReport.PricePerShare,
            fullDetailReport.CurMarketCap,
            fullDetailReport.EstimatedNextYearTotalReturnPercentage_FromCashFlow,
            fullDetailReport.EstimatedNextYearTotalReturnPercentage_FromOwnerEarnings,
            fullDetailReport.OverallScore,
            fullDetailReport.NotAvailableCount,
            fullDetailReport.MaxPrice,
            fullDetailReport.PercentageUpside,
            fullDetailReport.ReturnOnEquity_FromCashFlow,
            fullDetailReport.ReturnOnEquity_FromOwnerEarnings,
            fullDetailReport.ScoringState,
            fullDetailReport.MostRecentAnnualReportDate,
            fullDetailReport.MostRecentQuarterlyReportDate,
            fullDetailReport.LastUpdatedDate,
            scorecard,
            financial?.RoeNetIncome,
            financial?.RoeEconomic,
            financial?.EarningsYieldPct,
            financial?.LowerEarningsYieldPct);
    }

    private const string OrdinaryScorecard = "Ordinary";
}
