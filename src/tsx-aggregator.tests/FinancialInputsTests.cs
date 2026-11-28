using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using tsx_aggregator.models;

using static tsx_aggregator.tests.TestDataFactory;

namespace tsx_aggregator.tests;

/// <summary>
/// V5: the financial scorecard's inputs, computed by <see cref="CompanyReport"/> from the annual statements (2.5 of
/// "TSX Scoring Model Improvements", each data guard from a trace on the dev copy).
/// </summary>
public class FinancialInputsTests {
    private const long Shares = 100;
    private static readonly DateOnly Fy2021 = new(2021, 12, 31);
    private static readonly DateOnly Fy2022 = new(2022, 12, 31);
    private static readonly DateOnly Fy2023 = new(2023, 12, 31);

    private static CompanyReport NewReport() => new("FIN", "Financial Co", "TSX", Shares);

    /// <summary>
    /// A full annual set: net income to common <paramref name="netIncome"/> (EPS x shares agree unless
    /// <paramref name="eps"/> is given), equity, dividends, common issuance.
    /// </summary>
    private static void AddYear(CompanyReport report, DateOnly date, decimal equity, decimal netIncome = 100m,
        decimal dividends = 40m, decimal issued = 0m, decimal? eps = null, decimal shares = Shares, decimal? cashFlowNetIncome = null,
        decimal preferred = 0m, decimal assets = 10_000m, decimal separateAccounts = 0m, decimal saleGains = 0m) {
        report.AddAnnualBalanceSheet(date, CreateRawReport(
            ("StockholdersEquity", equity), ("PreferredStock", preferred), ("TotalAssets", assets), ("SeparateAccountAssets", separateAccounts)));
        report.AddAnnualIncomeStatement(date, CreateRawReport(
            ("NetIncomeCommonStockholders", netIncome), ("DilutedEPS", eps ?? netIncome / shares), ("DilutedAverageShares", shares)));
        report.AddAnnualCashFlowStatement(date, CreateRawReport(
            ("NetIncomeFromContinuingOperations", cashFlowNetIncome ?? netIncome), ("OperatingCashFlow", 50m),
            ("CashDividendsPaid", dividends), ("NetCommonStockIssuance", issued), ("GainLossOnSaleOfBusiness", -saleGains)));
    }

    private static FinancialInputs Inputs(CompanyReport report) {
        report.ProcessReports(new List<string>());
        return report.Financial!;
    }

    [Fact]
    public void EconomicEarnings_AreTheChangeInEquityPlusDividendsLessIssuance() {
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: 1_150m, netIncome: 120m, dividends: 40m, issued: 30m);

        IReadOnlyList<FinancialYear> years = Inputs(report).Years;

        _ = years.Should().HaveCount(2);
        _ = years[0].EconomicEarnings.Should().BeNull("2021 has no opening equity");
        _ = years[0].AverageCommonEquity.Should().BeNull();
        _ = years[1].Should().Be(new FinancialYear(Fy2022, 120m, 150m + 40m - 30m, 1_075m, 40m));
    }

    [Fact]
    public void PreferredShares_AreNotCommonEquity() {
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, preferred: 200m);
        AddYear(report, Fy2022, equity: 1_100m, preferred: 200m);

        _ = Inputs(report).Years[1].AverageCommonEquity.Should().Be((800m + 900m) / 2);
    }

    [Fact]
    public void PreferredShares_InOneYearOnly_AreAGapNotARedemption() {
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, preferred: 0m);
        AddYear(report, Fy2022, equity: 1_100m, preferred: 200m);

        _ = Inputs(report).Years[1].AverageCommonEquity.Should().Be(1_050m);
    }

    [Theory]
    [InlineData(330, true)]
    [InlineData(400, true)]
    [InlineData(401, false)]
    public void Opening_IsASheetAYearEarlier_UpTo400Days(int days, bool hasOpening) {
        // Under 330 days the closing year's cash-flow statement does not count at all (V12)
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2021.AddDays(days), equity: 1_100m);

        _ = Inputs(report).Years[1].AverageCommonEquity.Should().Be(hasOpening ? 1_050m : null);
    }

    [Fact]
    public void Opening_ASheetLessThanAYearEarlier_IsPassedOver() {
        // Another company's sheet (IMG), as for ROE
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        report.AddAnnualBalanceSheet(Fy2022.AddDays(-120), CreateRawReport(("StockholdersEquity", 9_000m)));
        AddYear(report, Fy2022, equity: 1_100m);

        _ = Inputs(report).Years.Single(y => y.YearEnd == Fy2022).AverageCommonEquity.Should().Be(1_050m);
    }

    [Fact]
    public void AYearWhoseCashFlowStatementDoesNotCount_IsLeftOut() {
        // V12: another company's statements 120 days after the year end
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2021.AddDays(120), equity: 9_000m, netIncome: 5_000m);
        AddYear(report, Fy2022, equity: 1_100m);

        _ = Inputs(report).Years.Select(y => y.YearEnd).Should().Equal(Fy2021, Fy2022);
    }

    [Fact]
    public void NetIncome_FarFromEpsTimesShares_TakesTheOneCloserToTheCashFlowStatement() {
        // SLF 2023: -8,426M net income against EPS 5.26
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, netIncome: -500m, eps: 1.2m, cashFlowNetIncome: 118m);

        _ = Inputs(report).Years[0].NetIncome.Should().Be(120m);
    }

    [Fact]
    public void NetIncome_EpsWrong_KeepsNetIncome() {
        // BNS 2024-25: EPS x shares far too high, net income agrees with the cash-flow statement
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, netIncome: 100m, eps: 6m, cashFlowNetIncome: 102m);

        _ = Inputs(report).Years[0].NetIncome.Should().Be(100m);
    }

    [Fact]
    public void NetIncome_NoneCloseToTheCashFlowStatement_IsNull() {
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, netIncome: 100m, eps: 3m, cashFlowNetIncome: 1_000m);

        _ = Inputs(report).Years[0].NetIncome.Should().BeNull();
    }

    [Theory]
    [InlineData(1.20, 100)]  // 20 off 120: within 25% of the larger
    [InlineData(1.40, null)] // 40 off 140: over 25% of the larger
    public void NetIncome_OffFromEps_WithoutACashFlowFigure_ToleratesUpTo25Percent(double eps, int? expected) {
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, netIncome: 100m, eps: (decimal)eps, cashFlowNetIncome: 0m);

        _ = Inputs(report).Years[0].NetIncome.Should().Be(expected);
    }

    [Fact]
    public void NetIncome_WithinFifteenPercentOfEps_IsKept() {
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, netIncome: 100m, eps: 1.14m, cashFlowNetIncome: 500m);

        _ = Inputs(report).Years[0].NetIncome.Should().Be(100m);
    }

    [Fact]
    public void SaleGains_AreTakenOutOfBothEarnings() {
        // TD 2025: 9.2B of gains
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: 1_100m, netIncome: 100m, dividends: 40m, saleGains: 30m);

        FinancialYear year = Inputs(report).Years[1];
        _ = year.NetIncome.Should().Be(70m);
        _ = year.EconomicEarnings.Should().Be(140m - 30m);
    }

    [Fact]
    public void SaleGains_OverThreeQuartersOfNetIncome_AreNotGains() {
        // GWO, IAG, SFC: billions under the key, not a sale
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, netIncome: 100m, saleGains: 76m);

        _ = Inputs(report).Years[0].NetIncome.Should().Be(100m);
    }

    [Fact]
    public void CashRaisedWithoutNewShares_EconomicEarningsFromTheShareCounts() {
        // GSY 2023-24: 300 of issuance in the cash-flow statement, the same share count
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: 1_100m, dividends: 40m, issued: 300m);

        // Book per share 10 -> 11, times 100 shares, + 40 of dividends. From the totals: 100 + 40 - 300 = -160.
        _ = Inputs(report).Years[1].EconomicEarnings.Should().Be(140m);
    }

    [Fact]
    public void SharesIssuedForATakeover_NoEconomicEarnings() {
        // NA 2025: 20% more shares, no cash for them
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: 1_400m, shares: 120m);

        _ = Inputs(report).Years[1].EconomicEarnings.Should().BeNull();
    }

    [Fact]
    public void SharesIssuedForCash_KeepEconomicEarnings() {
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: 1_300m, issued: 200m, shares: 120m);

        _ = Inputs(report).Years[1].EconomicEarnings.Should().Be(300m + 40m - 200m);
    }

    [Fact]
    public void ImplausibleShareCounts_AreNotUsed() {
        // BNS 2024: net income in the share count; the totals are used as they are
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: 1_100m, issued: 300m, shares: 201m, eps: 100m / 201m);

        _ = Inputs(report).Years[1].EconomicEarnings.Should().Be(100m + 40m - 300m);
    }

    [Fact]
    public void EquityToAssets_LeavesOutSegregatedFunds_FromTheLatestAnnualSheet() {
        var report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, assets: 5_000m);
        AddYear(report, Fy2022, equity: 500m, assets: 30_000m, separateAccounts: 20_000m);

        _ = Inputs(report).EquityToAssetsPct.Should().Be(5m);
    }

    [Fact]
    public void TangibleCommonEquity_IntangiblesOverHalfOfEquityAreIgnored() {
        // GWO, FFH: the provider's intangibles figure is most of equity
        var report = NewReport();
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(
            ("StockholdersEquity", 1_000m), ("Goodwill", 100m), ("OtherIntangibleAssets", 600m), ("TotalAssets", 10_000m)));
        report.AddAnnualIncomeStatement(Fy2021, CreateRawReport(("NetIncomeCommonStockholders", 100m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("NetIncomeFromContinuingOperations", 100m)));

        _ = Inputs(report).TangibleCommonEquity.Should().Be(900m);
    }

    [Fact]
    public void TangibleCommonEquity_WithGoodwillAndIntangibles() {
        var report = NewReport();
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(
            ("StockholdersEquity", 1_000m), ("PreferredStock", 50m), ("Goodwill", 100m), ("OtherIntangibleAssets", 200m), ("TotalAssets", 10_000m)));
        report.AddAnnualIncomeStatement(Fy2021, CreateRawReport(("NetIncomeCommonStockholders", 100m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(("NetIncomeFromContinuingOperations", 100m)));

        _ = Inputs(report).TangibleCommonEquity.Should().Be(650m);
    }

    [Fact]
    public void Dividends_PreferCommonDividends() {
        var report = NewReport();
        report.AddAnnualBalanceSheet(Fy2021, CreateRawReport(("StockholdersEquity", 1_000m)));
        report.AddAnnualIncomeStatement(Fy2021, CreateRawReport(("NetIncomeCommonStockholders", 100m)));
        report.AddAnnualCashFlowStatement(Fy2021, CreateRawReport(
            ("NetIncomeFromContinuingOperations", 100m), ("CommonStockDividendPaid", -30m), ("CashDividendsPaid", -45m)));

        _ = Inputs(report).Years[0].Dividends.Should().Be(30m);
    }

    [Fact]
    public void NoAnnualBalanceSheets_NoInputs() {
        var report = NewReport();
        report.ProcessReports(new List<string>());
        _ = report.Financial.Should().BeNull();
    }
}
