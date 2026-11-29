using System.Collections.Generic;

namespace tsx_aggregator.models;

/// <summary>The dashboard's figures over every company tsx-aggregator sends (GET companies/dashboard/aggregates).</summary>
/// <param name="TotalCompanies">Every company, scored or not.</param>
/// <param name="CompaniesRebuilding">Companies without stored figures the core can read, until the requeue (T8b); not in <paramref name="ScoreDistribution"/>.</param>
/// <param name="CompaniesFailed">Companies the core refused to score (tsx-aggregator logs why); not in <paramref name="ScoreDistribution"/>.</param>
/// <param name="CompaniesWithPriceData">Companies with a market cap (a quote and a share count), scored or not.</param>
/// <param name="CompaniesWithoutPriceData">The rest of <paramref name="TotalCompanies"/>.</param>
/// <param name="CompaniesPassingAllChecks">Scored 16 of 16.</param>
/// <param name="AverageEstimatedReturn_FromCashFlow">Mean of check 6's est. return over priced companies that have one, in percent: ordinary companies only, since a financial scorecard has no est. returns.</param>
/// <param name="AverageEstimatedReturn_FromOwnerEarnings">As <paramref name="AverageEstimatedReturn_FromCashFlow"/>, for check 7's.</param>
/// <param name="MedianEstimatedReturn_FromCashFlow">The median of the same values.</param>
/// <param name="MedianEstimatedReturn_FromOwnerEarnings">The median of check 7's, over the same companies.</param>
/// <param name="TotalMarketCap">Sum of the market caps of the priced companies.</param>
/// <param name="ScoreDistribution">Scored companies per score, highest first.</param>
/// <param name="ScoreCategoryStatistics">Per score of 1 or more, over priced companies; the returns ordinary companies only.</param>
public record DashboardAggregatesResponse(
    int TotalCompanies,
    int CompaniesRebuilding,
    int CompaniesFailed,
    int CompaniesWithPriceData,
    int CompaniesWithoutPriceData,
    int CompaniesPassingAllChecks,
    decimal AverageEstimatedReturn_FromCashFlow,
    decimal AverageEstimatedReturn_FromOwnerEarnings,
    decimal MedianEstimatedReturn_FromCashFlow,
    decimal MedianEstimatedReturn_FromOwnerEarnings,
    decimal TotalMarketCap,
    IReadOnlyList<ScoreDistributionItem> ScoreDistribution,
    IReadOnlyList<ScoreCategoryStats> ScoreCategoryStatistics);

public record ScoreDistributionItem(int Score, int Count);

public record ScoreCategoryStats(
    int Score,
    int Count,
    decimal SumMarketCap,
    decimal MeanMarketCap,
    decimal MedianMarketCap,
    decimal MeanReturnFromCashFlow,
    decimal MedianReturnFromCashFlow,
    decimal MeanReturnFromOwnerEarnings,
    decimal MedianReturnFromOwnerEarnings);
