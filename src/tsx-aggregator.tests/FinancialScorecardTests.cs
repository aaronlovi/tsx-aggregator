using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using tsx_aggregator.models;

namespace tsx_aggregator.tests;

/// <summary>
/// V5: the financial scorecard (2.5 of "TSX Scoring Model Improvements", agreed 2026-11-23 with check 7 at 8%), through
/// <see cref="CompanyFullDetailReport"/>. The base company is a bank that passes all 16: five years of 150M net income
/// and economic earnings on 1,000M of equity (15% ROE), 50M of dividends, 1,000M of tangible equity, 100M shares at $15.
/// </summary>
public class FinancialScorecardTests {
    private const decimal M = 1_000_000M;

    private static List<FinancialYear> Years(int count = 5, decimal netIncome = 150M * M, decimal? economic = 150M * M,
        decimal? equity = 1_000M * M, decimal dividends = 50M * M, int lastYear = 2025) =>
        [.. Enumerable.Range(lastYear - count + 1, count)
            .Select(y => new FinancialYear(new DateOnly(y, 12, 31), netIncome, economic, equity, dividends))];

    private static FinancialInputs Inputs(IReadOnlyList<FinancialYear>? years = null, decimal? equityToAssets = 6M, decimal? tangible = 1_000M * M) =>
        new(years ?? Years(), equityToAssets, tangible);

    private static CompanyFullDetailReport Report(FinancialGroup? group = FinancialGroup.Bank, FinancialInputs? inputs = null,
        decimal price = 15M, decimal? bookValue = 900M * M, decimal? adjustedRetainedEarnings = 500M * M, int annualReports = 5) => new(
        exchange: "TSX", companySymbol: "BNK", instrumentSymbol: "BNK", companyName: "Bank", instrumentName: "Bank",
        pricePerShare: price,
        curLongTermDebt: 50_000M * M, // a bank's debt: fails the ordinary check 1
        curShortTermDebt: 0M,
        curTotalShareholdersEquity: 1_100M * M,
        curBookValue: bookValue,
        curNumShares: 100_000_000,
        averageNetCashFlow: -500M * M, // deposits moving through: fails the ordinary cash-flow checks
        averageOwnerEarnings: -400M * M,
        latestOwnerEarnings: null,
        latestNetCashFlow: null,
        curDividendsPaid: 50M * M,
        averageDividendsPaid: 50M * M,
        curAdjustedRetainedEarnings: adjustedRetainedEarnings,
        oldestRetainedEarnings: 100M * M,
        numAnnualProcessedCashFlowReports: annualReports,
        roe: new RoeInputs(null, null, null, null, []),
        scoring: new ScoringOptions(),
        financialGroup: group,
        financialInputs: inputs ?? Inputs());

    private static CheckResult CheckOf(CompanyFullDetailReport report, int number) =>
        report.FinancialScorecard!.Checks.Single(c => c.Number == number).Result;

    [Fact]
    public void Base_PassesAllSixteen_AndTheScoreIsTheFinancialScorecards() {
        CompanyFullDetailReport report = Report();

        _ = report.FinancialScorecard!.Checks.Select(c => c.Number).Should().Equal(Enumerable.Range(1, 16));
        _ = report.FinancialScorecard.Checks.Should().OnlyContain(c => c.Result == CheckResult.Pass);
        _ = report.OverallScore.Should().Be(16);
        _ = report.NotAvailableCount.Should().Be(0);
        _ = report.DoesPassCheck_DebtToEquitySmallEnough.Should().Be(CheckResult.Fail, "the ordinary checks are still there to show");
    }

    [Fact]
    public void NotAFinancial_OrdinaryChecks() {
        CompanyFullDetailReport report = Report(group: null);

        _ = report.FinancialScorecard.Should().BeNull();
        _ = report.OverallScore.Should().BeLessThan(16);
        _ = report.AllChecks[0].Should().Be(report.DoesPassCheck_DebtToEquitySmallEnough);
    }

    [Theory]
    [InlineData(FinancialGroup.Bank, 5, true)]
    [InlineData(FinancialGroup.Bank, 4.9, false)]
    [InlineData(FinancialGroup.Lender, 10, true)]
    [InlineData(FinancialGroup.Lender, 9.9, false)]
    [InlineData(FinancialGroup.Insurer, 5, true)]
    [InlineData(FinancialGroup.Insurer, 4.9, false)]
    [InlineData(FinancialGroup.Investment, 30, true)]
    [InlineData(FinancialGroup.Investment, 29.9, false)]
    public void Check1_EquityToAssets_ByGroup(FinancialGroup group, double pct, bool passes) =>
        _ = CheckOf(Report(group, Inputs(equityToAssets: (decimal)pct)), 1).Should().Be(passes ? CheckResult.Pass : CheckResult.Fail);

    [Fact]
    public void Check1_WithoutAssets_IsNotAvailable() =>
        _ = CheckOf(Report(inputs: Inputs(equityToAssets: null)), 1).Should().Be(CheckResult.NotAvailable);

    [Theory]
    [InlineData(151, CheckResult.Pass)]
    [InlineData(150, CheckResult.Fail)]
    public void Check2_TangibleCommonEquity(int tangibleMillions, CheckResult expected) =>
        _ = CheckOf(Report(inputs: Inputs(tangible: tangibleMillions * M), price: 1M), 2).Should().Be(expected);

    [Fact]
    public void Check2_WithoutTangibleEquity_IsTheOrdinaryCheck() {
        _ = CheckOf(Report(inputs: Inputs(tangible: null), bookValue: 100M * M), 2).Should().Be(CheckResult.Fail);
        _ = CheckOf(Report(inputs: Inputs(tangible: null), bookValue: 900M * M), 2).Should().Be(CheckResult.Pass);
    }

    [Theory]
    [InlineData(17.14, CheckResult.Pass)]  // limit: 1,000M x (15 - 3) / 7 = 1,714.3M, $17.14 a share
    [InlineData(17.15, CheckResult.Fail)]
    public void Check3_PriceAgainstTangibleBookAtTheLowerRoe(double price, CheckResult expected) =>
        _ = CheckOf(Report(price: (decimal)price), 3).Should().Be(expected);

    [Fact]
    public void Check3_TheMultipleIsAtMostThree() {
        // 40% ROE: (40 - 3) / 7 = 5.3, held at 3: 3,000M
        FinancialInputs inputs = Inputs(Years(netIncome: 400M * M, economic: 400M * M));
        _ = Report(inputs: inputs).FinancialScorecard!.BookMultiple.Should().Be(3M);
        _ = CheckOf(Report(inputs: inputs, price: 30.01M), 3).Should().Be(CheckResult.Fail);
    }

    [Fact]
    public void Check3_UsesTheLowerOfTheTwoRoes() {
        // Economic earnings 100M: 10% ROE, multiple 1
        FinancialInputs inputs = Inputs(Years(economic: 100M * M));
        _ = Report(inputs: inputs).FinancialScorecard!.BookMultiple.Should().Be(1M);
        _ = CheckOf(Report(inputs: inputs, price: 10.01M), 3).Should().Be(CheckResult.Fail);
    }

    [Fact]
    public void Checks4And5_AveragesAboveZero() {
        _ = CheckOf(Report(inputs: Inputs(Years(netIncome: -1M))), 4).Should().Be(CheckResult.Fail);
        _ = CheckOf(Report(inputs: Inputs(Years(economic: -1M))), 5).Should().Be(CheckResult.Fail);
    }

    [Fact]
    public void Averages_NeedThreeYears_OverTheLastFive() {
        // Two years: n/a. Seven years: only the last five count (the first two are huge)
        _ = CheckOf(Report(inputs: Inputs(Years(count: 2))), 4).Should().Be(CheckResult.NotAvailable);
        List<FinancialYear> seven = [.. Years(count: 2, netIncome: 10_000M * M, lastYear: 2020), .. Years()];
        _ = Report(inputs: Inputs(seven)).FinancialScorecard!.NetIncome.Should().Be(150M * M);
    }

    [Theory]
    [InlineData(29.99, CheckResult.Pass)]  // 150M / 2,999M = 5.0017%
    [InlineData(30.00, CheckResult.Fail)]  // 5%: not over
    public void Check6_NetIncomeYieldOverFivePercent(double price, CheckResult expected) =>
        _ = CheckOf(Report(price: (decimal)price), 6).Should().Be(expected);

    [Theory]
    [InlineData(18.74, CheckResult.Pass)]  // 150M / 1,874M = 8.004%
    [InlineData(18.75, CheckResult.Pass)]  // exactly 8% passes (>= since 2026-11-29, as checks 6 and 7 of the ordinary scorecard)
    [InlineData(18.76, CheckResult.Fail)]  // 150M / 1,876M = 7.996%
    public void Check7_LowerEarningsYieldAtLeastEightPercent(double price, CheckResult expected) =>
        _ = CheckOf(Report(price: (decimal)price), 7).Should().Be(expected);

    [Theory]
    [InlineData(FinancialGroup.Bank, 60)]
    [InlineData(FinancialGroup.Lender, 60)]
    [InlineData(FinancialGroup.Insurer, 150)]
    [InlineData(FinancialGroup.Investment, 150)]
    public void LowerEarnings_BanksAndLendersAlsoTheLatestYear(FinancialGroup group, int expectedMillions) {
        List<FinancialYear> years = Years();
        years[^1] = years[^1] with { NetIncome = 60M * M };
        // The averages: net income (4 x 150 + 60) / 5 = 132, economic 150
        _ = Report(group, Inputs(years)).FinancialScorecard!.LowerEarnings.Should().Be(Math.Min(132, expectedMillions) * M);
    }

    [Fact]
    public void Check8_NetIncomeYieldUnderFortyPercent() =>
        _ = CheckOf(Report(price: 3.75M), 8).Should().Be(CheckResult.Fail); // 150M / 375M = 40%

    [Fact]
    public void Check9_Payout() {
        _ = CheckOf(Report(inputs: Inputs(Years(dividends: 105M * M))), 9).Should().Be(CheckResult.Pass); // 70%
        _ = CheckOf(Report(inputs: Inputs(Years(dividends: 106M * M))), 9).Should().Be(CheckResult.Fail);
        _ = CheckOf(Report(inputs: Inputs(Years(netIncome: -1M))), 9).Should().Be(CheckResult.Fail, "no earnings to pay from");
        _ = CheckOf(Report(inputs: Inputs(Years(count: 2))), 9).Should().Be(CheckResult.NotAvailable);
        // On the lower earnings: a bank's latest year of 60M makes 50M of dividends 83%, not 38% of the average net income
        List<FinancialYear> years = Years();
        years[^1] = years[^1] with { NetIncome = 60M * M };
        _ = CheckOf(Report(inputs: Inputs(years)), 9).Should().Be(CheckResult.Fail);
    }

    [Fact]
    public void Check10_EconomicEarningsAtLeast80PercentOfNetIncome() {
        _ = CheckOf(Report(inputs: Inputs(Years(economic: 120M * M))), 10).Should().Be(CheckResult.Pass);
        _ = CheckOf(Report(inputs: Inputs(Years(economic: 119M * M))), 10).Should().Be(CheckResult.Fail);
        _ = CheckOf(Report(inputs: Inputs(Years(netIncome: -1M))), 10).Should().Be(CheckResult.Fail, "no net income to measure against");
        _ = CheckOf(Report(inputs: Inputs(Years(economic: null))), 10).Should().Be(CheckResult.NotAvailable);
    }

    [Fact]
    public void Checks11And12_AreTheOrdinaryOnes() {
        _ = CheckOf(Report(adjustedRetainedEarnings: -1M), 11).Should().Be(CheckResult.Fail);
        _ = CheckOf(Report(annualReports: 3), 12).Should().Be(CheckResult.Fail);
    }

    [Fact]
    public void Check13_BookPlusDividendsGrowth() {
        // 70M on 1,000M: opening max(250, 1,000 - 35) = 965, 7.25% a year
        _ = CheckOf(Report(inputs: Inputs(Years(economic: 70M * M))), 13).Should().Be(CheckResult.Pass);
        // 67M: opening 966.5, 6.93%
        _ = CheckOf(Report(inputs: Inputs(Years(economic: 67M * M))), 13).Should().Be(CheckResult.Fail);
        _ = Report().FinancialScorecard!.BookPlusDividendsGrowth.Should().BeApproximately(150M / 925M, 0.000001M);
    }

    [Fact]
    public void Checks14And15_RoeOverTenPercent() {
        _ = CheckOf(Report(inputs: Inputs(Years(netIncome: 100M * M))), 14).Should().Be(CheckResult.Fail);
        _ = CheckOf(Report(inputs: Inputs(Years(netIncome: 101M * M))), 14).Should().Be(CheckResult.Pass);
        _ = CheckOf(Report(inputs: Inputs(Years(economic: 100M * M))), 15).Should().Be(CheckResult.Fail);
        _ = CheckOf(Report(inputs: Inputs(Years(equity: null))), 14).Should().Be(CheckResult.NotAvailable);
    }

    [Theory]
    [InlineData(FinancialGroup.Bank, 1, CheckResult.Pass)]
    [InlineData(FinancialGroup.Bank, 2, CheckResult.Fail)]
    [InlineData(FinancialGroup.Lender, 2, CheckResult.Fail)]
    [InlineData(FinancialGroup.Insurer, 4, CheckResult.Pass)]  // over 0, not 10%, for insurers and investment companies
    public void Check16_EconomicRoeInAllButOneYear(FinancialGroup group, int yearsAt8Percent, CheckResult expected) {
        List<FinancialYear> years = Years();
        for (int i = 0; i < yearsAt8Percent; i++)
            years[i] = years[i] with { EconomicEarnings = 80M * M };
        _ = CheckOf(Report(group, Inputs(years)), 16).Should().Be(expected);
    }

    [Fact]
    public void Check16_InvestmentCompanies_ALossYearIsTheOneMiss() {
        List<FinancialYear> years = Years();
        years[0] = years[0] with { EconomicEarnings = -10M * M };
        _ = CheckOf(Report(FinancialGroup.Investment, Inputs(years)), 16).Should().Be(CheckResult.Pass);
        years[1] = years[1] with { EconomicEarnings = 0M };
        _ = CheckOf(Report(FinancialGroup.Investment, Inputs(years)), 16).Should().Be(CheckResult.Fail);
    }

    [Fact]
    public void Insurers_2022IsNotAnEconomicYear() {
        // IFRS 17 reset insurers' equity in 2022
        List<FinancialYear> years = Years(count: 4, lastYear: 2023);
        years[2] = years[2] with { EconomicEarnings = -900M * M }; // 2022
        _ = Report(FinancialGroup.Insurer, Inputs(years)).FinancialScorecard!.EconomicEarnings.Should().Be(150M * M);
        _ = Report(FinancialGroup.Bank, Inputs(years)).FinancialScorecard!.EconomicEarnings.Should().Be(-112.5M * M);
    }

    [Fact]
    public void MaxPrice_TheLowerOfTheBookLimitAndTheLowerEarningsAtTheTarget() {
        // Book limit 1,714.3M; 12.5 x 150M = 1,875M. Per share: 17.14
        _ = Report().MaxPrice.Should().BeApproximately(1_000M * 12M / 7M / 100M, 0.0001M);
        // Economic 120M: ROE 12%, multiple 9/7 -> 1,285.7M; 12.5 x 120M = 1,500M
        _ = Report(inputs: Inputs(Years(economic: 120M * M))).MaxPrice.Should().BeApproximately(1_000M * 9M / 7M / 100M, 0.0001M);
        // Dividends don't matter; low earnings do: latest year 60M for a bank, 12.5 x 60M = 750M
        List<FinancialYear> years = Years();
        years[^1] = years[^1] with { NetIncome = 60M * M };
        _ = Report(inputs: Inputs(years)).MaxPrice.Should().Be(7.5M);
    }

    [Fact]
    public void MaxPrice_LowerEarningsBelowZero_IsNoMaxPriceAndNoUpside() {
        // W-9: a loss-making bank has no max price, not a negative one
        CompanyFullDetailReport report = Report(inputs: Inputs(Years(netIncome: -20M * M, economic: -20M * M)));

        _ = report.MaxPrice.Should().BeNull();
        _ = report.PercentageUpside.Should().BeNull();
    }

    [Fact]
    public void Values_AreShownWithEachCheck() {
        FinancialScorecard scorecard = Report().FinancialScorecard!;
        _ = scorecard.Checks[0].Value.Should().Be(6M);
        _ = scorecard.Checks[6].Value.Should().Be(10M); // 150M / 1,500M
        _ = scorecard.Checks[13].Value.Should().Be(15M);
        _ = scorecard.Checks[15].Value.Should().Be(5);
        _ = scorecard.Checks[15].OutOf.Should().Be(5);
    }
}
