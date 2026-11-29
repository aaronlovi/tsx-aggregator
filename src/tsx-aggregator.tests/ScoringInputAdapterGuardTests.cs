using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Input;
using tsx_aggregator.models;
using Xunit;
using static tsx_aggregator.tests.TestDataFactory;
using CoreFinancialYear = InnoAndLogic.Scoring.Rules.Input.FinancialYear;
using TsxFinancialGroup = tsx_aggregator.models.FinancialGroup;

namespace tsx_aggregator.tests;

/// <summary>
/// V5's guards passed to the shared core as overrides (Shared Scoring LLD 4.1, 4.4, 14.1, T5b): economic earnings from
/// the share counts (GSY) or none (NA's takeover) as W-14 overrides, and the provider's intangibles mistake (GWO, FFH)
/// as the tangible-equity intangibles.
/// </summary>
public class ScoringInputAdapterGuardTests {
    private const long Shares = 100;
    private static readonly DateOnly Fy2021 = new(2021, 12, 31);
    private static readonly DateOnly Fy2022 = new(2022, 12, 31);

    private static CompanyReport NewReport() => new("FIN", "Financial Co", "TSX", Shares);

    /// <summary>A full annual set, as FinancialInputsTests builds it.</summary>
    private static void AddYear(CompanyReport report, DateOnly date, decimal equity, decimal netIncome = 100m, decimal dividends = 40m,
        decimal issued = 0m, decimal shares = Shares, decimal? aoci = null, decimal intangibles = 0m, decimal saleGains = 0m) {
        RawReportDataMap sheet = CreateRawReport(("StockholdersEquity", equity), ("TotalAssets", 10_000m), ("OtherIntangibleAssets", intangibles));
        if (aoci is decimal a)
            sheet["GainsLossesNotAffectingRetainedEarnings"] = a;
        report.AddAnnualBalanceSheet(date, sheet);
        report.AddAnnualIncomeStatement(date, CreateRawReport(
            ("NetIncomeCommonStockholders", netIncome), ("DilutedEPS", netIncome / shares), ("DilutedAverageShares", shares)));
        report.AddAnnualCashFlowStatement(date, CreateRawReport(
            ("NetIncomeFromContinuingOperations", netIncome), ("OperatingCashFlow", 50m), ("ChangesInCash", 1m),
            ("CashDividendsPaid", dividends), ("NetCommonStockIssuance", issued), ("GainLossOnSaleOfBusiness", -saleGains)));
    }

    private static CompanyInput Build(CompanyReport report, TsxFinancialGroup group) {
        report.ProcessReports(new List<string>());
        return ScoringInputAdapter.Build(report, "CAD", group);
    }

    private static CoreFinancialYear YearOf(CompanyInput input, DateOnly date) {
        foreach (CoreFinancialYear year in input.FinancialYears) {
            if (year.YearEnd == date)
                return year;
        }
        throw new InvalidOperationException($"no financial year {date}");
    }

    [Fact]
    public void Build_WhenCashWasRaisedWithoutNewShares_OverridesEconomicEarningsFromTheShareCounts() {
        // GSY 2023-24: 300 of issuance, the same share count. Book per share 10 -> 11, x 100 shares, + 40 of dividends.
        CompanyReport report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: 1_100m, dividends: 40m, issued: 300m);

        CoreFinancialYear year = YearOf(Build(report, TsxFinancialGroup.Insurer), Fy2022);

        Assert.True(year.HasEconomicEarningsOverride);
        Assert.Equal(140m, year.EconomicEarningsOverride);
    }

    [Fact]
    public void Build_WhenAGuardedYearHasSaleGains_PassesTheOverrideBeforeTheGains() {
        // The core subtracts SaleGains from an override too (LLD 6.7), so the override must not have them taken out.
        CompanyReport report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: 1_100m, dividends: 40m, issued: 300m, saleGains: 25m);

        CoreFinancialYear year = YearOf(Build(report, TsxFinancialGroup.Insurer), Fy2022);

        Assert.Equal(140m, year.EconomicEarningsOverride);
        Assert.Equal(25m, year.SaleGains);
    }

    [Fact]
    public void Build_WhenSharesWereIssuedForATakeover_OverridesEconomicEarningsWithNone() {
        // NA 2025: 20% more shares, no cash for them.
        CompanyReport report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: 1_400m, shares: 120m);

        CoreFinancialYear year = YearOf(Build(report, TsxFinancialGroup.Bank), Fy2022);

        Assert.True(year.HasEconomicEarningsOverride);
        Assert.Null(year.EconomicEarningsOverride);
    }

    [Theory]
    [InlineData(1_300, 200, 120)] // shares issued for cash: the core's own formula
    [InlineData(1_100, 300, 201)] // an implausible share count (BNS 2024): the totals as they are
    [InlineData(1_150, 30, 100)]  // ordinary issuance
    public void Build_WhenNoGuardApplies_HasNoOverride(int equity, int issued, int shares) {
        CompanyReport report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m);
        AddYear(report, Fy2022, equity: equity, issued: issued, shares: shares);

        CoreFinancialYear year = YearOf(Build(report, TsxFinancialGroup.Bank), Fy2022);

        Assert.False(year.HasEconomicEarningsOverride);
        Assert.Null(year.EconomicEarningsOverride);
    }

    [Fact]
    public void Build_WhenALendersShareCountGuardApplies_LeavesTheAociChangeOutOfTheOverride() {
        // M-18: a bank's or lender's AOCI change is out of economic earnings, the guard's value included (GSY is a lender).
        CompanyReport report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, aoci: 10m);
        AddYear(report, Fy2022, equity: 1_100m, dividends: 40m, issued: 300m, aoci: 25m);

        Assert.Equal(140m - 15m, YearOf(Build(report, TsxFinancialGroup.Lender), Fy2022).EconomicEarningsOverride);
    }

    [Fact]
    public void Build_WhenAnInsurersShareCountGuardApplies_KeepsTheAociChange() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2021, equity: 1_000m, aoci: 10m);
        AddYear(report, Fy2022, equity: 1_100m, dividends: 40m, issued: 300m, aoci: 25m);

        Assert.Equal(140m, YearOf(Build(report, TsxFinancialGroup.Insurer), Fy2022).EconomicEarningsOverride);
    }

    [Theory]
    [InlineData(600, 0)]    // over half of equity: the provider's mistake (GWO, FFH), not intangibles
    [InlineData(500, null)] // half: real intangibles
    public void Build_WhenIntangiblesAreOverHalfOfEquity_PassesZeroIntangiblesForTangibleEquity(int intangibles, int? expected) {
        CompanyReport report = NewReport();
        AddYear(report, Fy2022, equity: 1_000m, intangibles: intangibles);

        CompanyInput input = Build(report, TsxFinancialGroup.Insurer);

        Assert.Equal(expected, input.TangibleEquityIntangibles);
        Assert.Equal(intangibles, input.LatestBalanceSheet.Intangibles); // the book value shown keeps them (tsx review 1.7)
    }

    [Fact]
    public void Build_WhenTheCompanyIsOrdinary_HasNoTangibleEquityGuard() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2022, equity: 1_000m, intangibles: 600m);
        report.ProcessReports(new List<string>());

        Assert.Null(ScoringInputAdapter.Build(report, "CAD", group: null).TangibleEquityIntangibles);
    }
}
