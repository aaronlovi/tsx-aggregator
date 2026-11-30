using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Input;
using InnoAndLogic.Scoring.Rules.Options;
using tsx_aggregator.models;
using Xunit;
using static tsx_aggregator.tests.TestDataFactory;
using CoreAggregator = InnoAndLogic.Scoring.Rules.Aggregation.Aggregator;
using CoreFinancialGroup = InnoAndLogic.Scoring.Rules.Common.FinancialGroup;
using CoreFinancialYear = InnoAndLogic.Scoring.Rules.Input.FinancialYear;
using TsxFinancialGroup = tsx_aggregator.models.FinancialGroup;

namespace tsx_aggregator.tests;

/// <summary>
/// The shared core adapter's financial inputs (Shared Scoring LLD 4.4, 14.1, T5a): the group, net income to common
/// reconciled as V5 does, common dividends, the sale-gain guard, IFRS 17's reset year, AOCI, preferred shares and assets.
/// </summary>
public class ScoringInputAdapterFinancialTests {
    private static readonly DateOnly Fy2022 = new(2022, 12, 31);
    private static readonly DateOnly Fy2023 = new(2023, 12, 31);
    private static readonly DateOnly Fy2024 = new(2024, 12, 31);

    private static CompanyReport NewReport() => new("TST", "Test Co", "TSX", 1000);

    private static CompanyInput Build(CompanyReport report, TsxFinancialGroup? group) {
        report.ProcessReports(new List<string>());
        return ScoringInputAdapter.Build(report, "CAD", group, new AggregationRules());
    }

    /// <summary>A full annual set of a financial company, with net income to common agreeing with EPS × shares.</summary>
    private static void AddYear(CompanyReport report, DateOnly date, decimal netIncome = 100m, decimal equity = 1000m,
        (string Key, decimal Value)[]? cash = null, (string Key, decimal Value)[]? income = null, (string Key, decimal Value)[]? sheet = null) {
        RawReportDataMap cashFlow = CreateRawReport(("NetIncomeFromContinuingOperations", netIncome), ("OperatingCashFlow", 50m), ("ChangesInCash", 1m));
        foreach ((string key, decimal value) in cash ?? Array.Empty<(string, decimal)>())
            cashFlow[key] = value;
        RawReportDataMap incomeStatement = CreateRawReport(("NetIncomeCommonStockholders", netIncome), ("DilutedEPS", netIncome / 10m), ("DilutedAverageShares", 10m));
        foreach ((string key, decimal value) in income ?? Array.Empty<(string, decimal)>())
            incomeStatement[key] = value;
        RawReportDataMap balanceSheet = CreateRawReport(("StockholdersEquity", equity), ("TotalAssets", 10_000m));
        foreach ((string key, decimal value) in sheet ?? Array.Empty<(string, decimal)>())
            balanceSheet[key] = value;
        report.AddAnnualCashFlowStatement(date, cashFlow);
        report.AddAnnualIncomeStatement(date, incomeStatement);
        report.AddAnnualBalanceSheet(date, balanceSheet);
    }

    private static CoreFinancialYear YearOf(CompanyInput input, DateOnly date) {
        foreach (CoreFinancialYear year in input.FinancialYears) {
            if (year.YearEnd == date)
                return year;
        }
        throw new InvalidOperationException($"no financial year {date}");
    }

    [Fact]
    public void Build_WhenTheCompanyIsOrdinary_HasNoFinancialInputs() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024);

        CompanyInput input = Build(report, null);

        Assert.Equal(CoreFinancialGroup.None, input.Group);
        Assert.Empty(input.FinancialYears);
        Assert.False(input.ExcludeAociFromEconomicEarnings);
        Assert.Null(input.LatestAnnualTotalAssets);
        Assert.Null(input.LatestAnnualSeparateAccountAssets);
    }

    [Theory]
    [InlineData(TsxFinancialGroup.Bank, CoreFinancialGroup.Bank, true)]
    [InlineData(TsxFinancialGroup.Lender, CoreFinancialGroup.Lender, true)]
    [InlineData(TsxFinancialGroup.Insurer, CoreFinancialGroup.Insurer, false)]
    [InlineData(TsxFinancialGroup.Investment, CoreFinancialGroup.Investment, false)]
    public void Build_WhenTheCompanyIsFinancial_PassesItsGroupAndExcludesAociForBanksAndLenders(
        TsxFinancialGroup group, CoreFinancialGroup expected, bool excludeAoci) {
        // Q-16 (a), as M-18 measured: the AOCI change is left out of a bank's or lender's economic earnings.
        CompanyReport report = NewReport();
        AddYear(report, Fy2023);
        AddYear(report, Fy2024, sheet: new[] { ("SeparateAccountAssets", 2_000m), ("TotalAssets", 12_000m) });

        CompanyInput input = Build(report, group);

        Assert.Equal(expected, input.Group);
        Assert.Equal(excludeAoci, input.ExcludeAociFromEconomicEarnings);
        Assert.Equal(new[] { Fy2024, Fy2023 }, new[] { input.FinancialYears[0].YearEnd, input.FinancialYears[1].YearEnd });
        Assert.Equal(12_000m, input.LatestAnnualTotalAssets);
        Assert.Equal(2_000m, input.LatestAnnualSeparateAccountAssets);
    }

    [Fact]
    public void Build_WhenNetIncomeAgreesWithEps_PassesItWithDividendsAndNoOverride() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, netIncome: 100m, cash: new[] { ("CommonStockDividendPaid", -40m), ("CashDividendsPaid", -55m) });

        CoreFinancialYear year = Assert.Single(Build(report, TsxFinancialGroup.Bank).FinancialYears);

        Assert.Equal(new CoreFinancialYear(Fy2024, NetIncomeToCommon: 100m, CommonDividends: 40m, SaleGains: 0m,
            EconomicEarningsUsable: true, HasEconomicEarningsOverride: false, EconomicEarningsOverride: null), year);
    }

    [Fact]
    public void Build_WhenOnlyTotalDividendsAreReported_PassesThemAsCommonDividends() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, cash: new[] { ("CashDividendsPaid", -55m) });

        Assert.Equal(55m, Assert.Single(Build(report, TsxFinancialGroup.Bank).FinancialYears).CommonDividends);
    }

    [Fact]
    public void Build_WhenTheIncomeStatementDisagreesWithEps_PicksTheFigureNearerTheCashFlowStatement() {
        // SLF, IAG, POW 2023: the income statement is wrong; BNS 2024-25: EPS is.
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, netIncome: 100m, income: new[] { ("NetIncomeCommonStockholders", 300m), ("DilutedEPS", 10.5m) });

        Assert.Equal(105m, Assert.Single(Build(report, TsxFinancialGroup.Insurer).FinancialYears).NetIncomeToCommon);
    }

    [Fact]
    public void Build_WhenEpsIsWrongButNetIncomeAgreesWithTheCashFlowStatement_KeepsNetIncome() {
        // BNS 2024-25: EPS × shares far too high
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, netIncome: 100m, income: new[] { ("DilutedEPS", 60m) }, cash: new[] { ("NetIncomeFromContinuingOperations", 102m) });

        Assert.Equal(100m, Assert.Single(Build(report, TsxFinancialGroup.Insurer).FinancialYears).NetIncomeToCommon);
    }

    [Theory]
    [InlineData(12.0, 100)]  // EPS × shares 120: 20 off, within 25% of the larger
    [InlineData(14.0, null)] // 140: 40 off, over 25%
    public void Build_WhenNetIncomeIsOffFromEpsWithoutACashFlowFigure_ToleratesUpTo25Percent(double eps, int? expected) {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, netIncome: 100m, income: new[] { ("DilutedEPS", (decimal)eps) }, cash: new[] { ("NetIncomeFromContinuingOperations", 0m) });

        Assert.Equal(expected, Assert.Single(Build(report, TsxFinancialGroup.Insurer).FinancialYears).NetIncomeToCommon);
    }

    [Fact]
    public void Build_WhenNetIncomeIsWithin15PercentOfEps_KeepsItWhateverTheCashFlowStatementSays() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, netIncome: 100m, income: new[] { ("DilutedEPS", 11.4m) }, cash: new[] { ("NetIncomeFromContinuingOperations", 500m) });

        Assert.Equal(100m, Assert.Single(Build(report, TsxFinancialGroup.Insurer).FinancialYears).NetIncomeToCommon);
    }

    [Fact]
    public void Build_WhenNetIncomeCannotBeReconciled_PassesNone() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, netIncome: 100m, income: new[] { ("NetIncomeCommonStockholders", 300m), ("DilutedEPS", 50m) });

        Assert.Null(Assert.Single(Build(report, TsxFinancialGroup.Insurer).FinancialYears).NetIncomeToCommon);
    }

    [Fact]
    public void Build_WhenAYearHasNoIncomeStatement_PassesItWithoutNetIncome() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2023);
        report.AddAnnualCashFlowStatement(Fy2024, CreateRawReport(("NetIncomeFromContinuingOperations", 100m), ("ChangesInCash", 1m)));

        CompanyInput input = Build(report, TsxFinancialGroup.Bank);

        Assert.Equal(2, input.FinancialYears.Count);
        Assert.Null(YearOf(input, Fy2024).NetIncomeToCommon);
    }

    [Theory]
    [InlineData(-20, -5, 25)] // gains on a business and on property sold are not earnings
    [InlineData(-60, -20, 0)] // over 75% of net income: not a gain on a sale (GWO, IAG)
    [InlineData(30, 10, 0)]   // losses are not added back
    public void Build_WhenAYearHasGainsOnSales_PassesThemUnlessTooLarge(int business, int property, int expected) {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, netIncome: 100m, cash: new[] { ("GainLossOnSaleOfBusiness", (decimal)business), ("GainLossOnSaleOfPPE", (decimal)property) });

        Assert.Equal(expected, Assert.Single(Build(report, TsxFinancialGroup.Lender).FinancialYears).SaleGains);
    }

    [Fact]
    public void Build_WhenTheInstrumentsSaleGainsAreTrusted_PassesThemOverTheGuard() {
        // SFC's 2023 gain on buying ivari, 448M, is over 75% of its net income and real (ScoringExceptions, V21).
        CompanyReport report = new("SFC", "Sagicor", "TSX", 1000);
        AddYear(report, Fy2024, netIncome: 100m, cash: new[] { ("GainLossOnSaleOfBusiness", -84m) });

        Assert.Equal(84m, Assert.Single(Build(report, TsxFinancialGroup.Insurer).FinancialYears).SaleGains);
    }

    [Theory]
    [InlineData(TsxFinancialGroup.Insurer, false)]
    [InlineData(TsxFinancialGroup.Bank, true)]
    public void Build_WhenAnInsurersYearIs2022_MarksItsEconomicEarningsUnusable(TsxFinancialGroup group, bool usable2022) {
        // IFRS 17 reset insurers' 2022 equity, so its change is not earnings.
        CompanyReport report = NewReport();
        AddYear(report, Fy2022);
        AddYear(report, Fy2023);

        CompanyInput input = Build(report, group);

        Assert.Equal(usable2022, YearOf(input, Fy2022).EconomicEarningsUsable);
        Assert.True(YearOf(input, Fy2023).EconomicEarningsUsable);
    }

    [Fact]
    public void Build_WhenSheetsReportPreferredSharesAndAoci_PassesThem() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, sheet: new[] { ("PreferredStock", 150m), ("GainsLossesNotAffectingRetainedEarnings", -30m) });

        BalanceSheet sheet = Assert.Single(Build(report, TsxFinancialGroup.Bank).AnnualBalanceSheets);

        Assert.Equal(150m, sheet.PreferredValue);
        Assert.Equal(-30m, sheet.Aoci);
    }

    [Fact]
    public void Build_WhenAFinancialSheetHasOtherCapitalStockButNoPreferredStock_PassesItAsPreferred() {
        // EQB's limited recourse capital notes are TMX's OtherCapitalStock (Scoring Fixes Plan V15).
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, sheet: new[] { ("OtherCapitalStock", 345m) });

        BalanceSheet sheet = Assert.Single(Build(report, TsxFinancialGroup.Bank).AnnualBalanceSheets);

        Assert.Equal(345m, sheet.PreferredValue);
    }

    [Fact]
    public void Build_WhenAFinancialSheetHasPreferredStockAndOtherCapitalStock_PassesThePreferredStock() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, sheet: new[] { ("PreferredStock", 150m), ("OtherCapitalStock", 345m) });

        BalanceSheet sheet = Assert.Single(Build(report, TsxFinancialGroup.Insurer).AnnualBalanceSheets);

        Assert.Equal(150m, sheet.PreferredValue);
    }

    [Fact]
    public void Build_WhenOtherCapitalStockIsMostOfAFinancialSheetsEquity_PassesNoPreferred() {
        // PHYS (Investment): its trust units are tagged OtherCapitalStock, 84-98% of equity.
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, equity: 1000m, sheet: new[] { ("OtherCapitalStock", 900m) });

        BalanceSheet sheet = Assert.Single(Build(report, TsxFinancialGroup.Investment).AnnualBalanceSheets);

        Assert.Null(sheet.PreferredValue);
    }

    [Fact]
    public void Build_WhenAnOrdinarySheetHasOtherCapitalStock_PassesNoPreferred() {
        // Only financial groups read OtherCapitalStock as preferred; the ordinary scorecard's book keeps it (V15).
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, sheet: new[] { ("OtherCapitalStock", 345m) });

        BalanceSheet sheet = Assert.Single(Build(report, group: null).AnnualBalanceSheets);

        Assert.Null(sheet.PreferredValue);
    }

    [Fact]
    public void Aggregate_WhenABankHasThreeYears_ComputesTheFinancialFigures() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2022, netIncome: 100m, equity: 1000m);
        AddYear(report, Fy2023, netIncome: 110m, equity: 1100m);
        AddYear(report, Fy2024, netIncome: 120m, equity: 1200m);

        CompanyInput input = Build(report, TsxFinancialGroup.Bank);
        Result<CompanyFigures> figures = CoreAggregator.Aggregate(input, new AggregationRules());

        Assert.True(figures.IsSuccess, figures.ErrorMessage);
        Assert.NotNull(figures.Value!.Financial);
        Assert.Equal(110m, figures.Value.Financial!.AverageNetIncome);
    }
}
