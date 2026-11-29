using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Input;
using tsx_aggregator.models;
using Xunit;
using static tsx_aggregator.tests.TestDataFactory;

namespace tsx_aggregator.tests;

/// <summary>
/// The shared core adapter's capex per year (Shared Scoring LLD 4.2, 14.1, T4b): the purchases figure, whether it is
/// already net of PP&amp;E sales, and the sales for the core's median (W-4); V11's capex filed as investments; the
/// PurchaseOfPPE sign fault (PLZ.UN, TF), as measured in M-18.
/// </summary>
public class ScoringInputAdapterCapexTests {
    private static readonly DateOnly Fy2022 = new(2022, 12, 31);
    private static readonly DateOnly Fy2023 = new(2023, 12, 31);
    private static readonly DateOnly Fy2024 = new(2024, 12, 31);

    private static CompanyReport NewReport() => new("TST", "Test Co", "TSX", 1000);

    /// <summary>An annual cash-flow statement with operating cash flow, a cash change and the given extra keys.</summary>
    private static void AddYear(CompanyReport report, DateOnly date, params (string Key, decimal Value)[] keys) {
        RawReportDataMap statement = CreateRawReport(("OperatingCashFlow", 500m), ("ChangesInCash", 1m));
        foreach ((string key, decimal value) in keys)
            statement[key] = value;
        report.AddAnnualCashFlowStatement(date, statement);
    }

    private static AnnualYear OnlyYear(CompanyReport report) {
        report.ProcessReports(new List<string>());
        return Assert.Single(ScoringInputAdapter.Years(report));
    }

    private static AnnualYear YearOf(CompanyReport report, DateOnly date) {
        report.ProcessReports(new List<string>());
        foreach (AnnualYear year in ScoringInputAdapter.Years(report)) {
            if (year.YearEnd == date)
                return year;
        }
        throw new InvalidOperationException($"no year {date}");
    }

    private static void AssertCapex(AnnualYear year, decimal? purchases, bool isNetOfSales, decimal ppeSales) {
        Assert.Equal(purchases, year.CapexPurchases);
        Assert.Equal(isNetOfSales, year.CapexIsNetOfSales);
        Assert.Equal(ppeSales, year.PpeSales);
    }

    [Fact]
    public void Years_WhenPurchasesAndSalesAreReported_PassesPurchasesAsSpendingAndSalesForTheMedian() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("PurchaseOfPPE", -120m), ("SaleOfPPE", 15m));

        AssertCapex(OnlyYear(report), purchases: 120m, isNetOfSales: false, ppeSales: 15m);
    }

    [Fact]
    public void Years_WhenTheSaleIsNegative_FoldsItIntoPurchases() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("PurchaseOfPPE", -120m), ("SaleOfPPE", -8m));

        AssertCapex(OnlyYear(report), purchases: 128m, isNetOfSales: false, ppeSales: 0m);
    }

    [Fact]
    public void Years_WhenPurchasesAndANetFigureAreReported_UsesPurchasesWithNoFloorAtTheNetOutflow() {
        // O-5: tsx's Min(net, purchases + sales) is dropped; the core nets sales up to the median.
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("PurchaseOfPPE", -120m), ("SaleOfPPE", 15m), ("NetPPEPurchaseAndSale", -150m));

        AssertCapex(OnlyYear(report), purchases: 120m, isNetOfSales: false, ppeSales: 15m);
    }

    [Fact]
    public void Years_WhenOnlyANetOutflowIsReported_PassesItAsNetOfSales() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("NetPPEPurchaseAndSale", -90m), ("SaleOfPPE", 4m));

        AssertCapex(OnlyYear(report), purchases: 90m, isNetOfSales: true, ppeSales: 4m);
    }

    [Fact]
    public void Years_WhenOnlyANetSaleIsReportedWithReportedCapex_UsesTheReportedCapex() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("NetPPEPurchaseAndSale", 10m), ("CapitalExpenditureReported", 70m));

        AssertCapex(OnlyYear(report), purchases: 70m, isNetOfSales: true, ppeSales: 0m);
    }

    [Fact]
    public void Years_WhenOnlyANetSaleIsReported_HasNoCapexFigure() {
        // A net sale without purchases to check it against is not trusted (decision 21).
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("NetPPEPurchaseAndSale", 10m));

        AssertCapex(OnlyYear(report), purchases: null, isNetOfSales: false, ppeSales: 0m);
    }

    [Fact]
    public void Years_WhenOnlyReportedCapexIsGiven_PassesItAsNetOfSales() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("CapitalExpenditureReported", 66m));

        AssertCapex(OnlyYear(report), purchases: 66m, isNetOfSales: true, ppeSales: 0m);
    }

    [Fact]
    public void Years_WhenOnlyANegativeCapitalExpenditureIsGiven_PassesItAsNetOfSales() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("CapitalExpenditure", -55m));

        AssertCapex(OnlyYear(report), purchases: 55m, isNetOfSales: true, ppeSales: 0m);
    }

    [Theory]
    [InlineData("CapitalExpenditure", 55)]
    [InlineData("SaleOfPPE", 9)]
    public void Years_WhenThereIsNoUsableCapexKey_HasNoCapexFigure(string key, int value) {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, (key, value));

        Assert.Null(OnlyYear(report).CapexPurchases);
    }

    [Fact]
    public void Years_WhenEveryPurchaseIsPositiveAndNoNetOutflow_FlipsThemAsASignFault() {
        // PLZ.UN 2022-2025: TMX reports purchases with the wrong sign.
        CompanyReport report = NewReport();
        AddYear(report, Fy2023, ("PurchaseOfPPE", 40m));
        AddYear(report, Fy2024, ("PurchaseOfPPE", 45m), ("NetPPEPurchaseAndSale", 0m));

        Assert.Equal(40m, YearOf(report, Fy2023).CapexPurchases);
        Assert.Equal(45m, YearOf(report, Fy2024).CapexPurchases);
    }

    [Fact]
    public void Years_WhenAnotherYearHasANegativePurchase_DoesNotFlipAPositiveOne() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2023, ("PurchaseOfPPE", -40m));
        AddYear(report, Fy2024, ("PurchaseOfPPE", 45m));

        Assert.Equal(40m, YearOf(report, Fy2023).CapexPurchases);
        Assert.Equal(0m, YearOf(report, Fy2024).CapexPurchases); // a positive purchase is no spending: capex 0, as W-4 gives
    }

    [Fact]
    public void Years_WhenAStatementV12DroppedHasANegativePurchase_DoesNotFlip() {
        // The convention is judged over every kept statement, as M-18 measured, V12's drops included: here an interim
        // report filed as annual after the last year end (CPKR's shape), which V12b leaves to V12.
        CompanyReport report = NewReport();
        AddYear(report, Fy2023, ("PurchaseOfPPE", 40m));
        AddYear(report, Fy2024, ("PurchaseOfPPE", 45m));
        AddYear(report, Fy2024.AddDays(90), ("PurchaseOfPPE", -5m));

        Assert.Equal(0m, YearOf(report, Fy2023).CapexPurchases);
        Assert.Equal(0m, YearOf(report, Fy2024).CapexPurchases);
    }

    [Fact]
    public void Years_WhenPurchasesAndSalesAreSwapped_CountsTheNegativeSaleAsTheSpending() {
        // BBUC 2024-25: TMX files the purchases (-2,520) as SaleOfPPE and the proceeds (+211) as PurchaseOfPPE; the net
        // line (-2,309) agrees. Folding the negative sale into purchases gives the real capex.
        CompanyReport report = NewReport();
        AddYear(report, Fy2023, ("PurchaseOfPPE", -634m), ("SaleOfPPE", 19m), ("NetPPEPurchaseAndSale", -615m));
        AddYear(report, Fy2024, ("PurchaseOfPPE", 211m), ("SaleOfPPE", -2520m), ("NetPPEPurchaseAndSale", -2309m));

        AssertCapex(YearOf(report, Fy2024), purchases: 2309m, isNetOfSales: false, ppeSales: 0m);
    }

    [Fact]
    public void Years_WhenThatYearHasANetOutflow_DoesNotFlipItsPositivePurchase() {
        // A positive purchase beside a net outflow may be a real net sale line: never flipped (Aaron, 2026-11-28).
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("PurchaseOfPPE", 45m), ("NetPPEPurchaseAndSale", -30m));

        AssertCapex(OnlyYear(report), purchases: 0m, isNetOfSales: false, ppeSales: 0m);
    }

    [Fact]
    public void Years_WhenAYearWithDaHasNoCapexButInvestmentPurchasesLookLikeIt_UsesThemAsCapex() {
        // V11: CVE 2023-25, SU 2025 file capex as investment purchases.
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("DepreciationAndAmortization", 100m),
            ("NetInvestmentPropertiesPurchaseAndSale", -120m), ("NetInvestmentPurchaseAndSale", -120m), ("PurchaseOfInvestment", -120m));

        AssertCapex(OnlyYear(report), purchases: 120m, isNetOfSales: true, ppeSales: 0m);
    }

    [Fact]
    public void Years_WhenTheCompanyFilesCapexAsInvestments_AddsThemToAYearWithTooLittleCapex() {
        // V11's second pass: CVE 2022, whose capex key is nearly empty.
        CompanyReport report = NewReport();
        AddYear(report, Fy2023, ("DepreciationAndAmortization", 100m), ("PurchaseOfPPE", -10m), ("SaleOfPPE", 2m),
            ("NetInvestmentPropertiesPurchaseAndSale", -90m), ("NetInvestmentPurchaseAndSale", -90m), ("PurchaseOfInvestment", -90m));
        AddYear(report, Fy2024, ("DepreciationAndAmortization", 100m),
            ("NetInvestmentPropertiesPurchaseAndSale", -120m), ("NetInvestmentPurchaseAndSale", -120m), ("PurchaseOfInvestment", -120m));

        AssertCapex(YearOf(report, Fy2023), purchases: 98m, isNetOfSales: true, ppeSales: 2m); // -(-10 + 2 - 90)
    }

    [Theory]
    [InlineData(24, 114)] // under a quarter of D&A: the investments are added (24 + 90)
    [InlineData(25, 25)]  // a quarter of D&A: left alone
    public void Years_WhenTheCompanyFilesCapexAsInvestments_AddsThemOnlyBelowAQuarterOfDa(int purchase, int expected) {
        CompanyReport report = NewReport();
        AddYear(report, Fy2023, ("DepreciationAndAmortization", 100m), ("PurchaseOfPPE", -purchase),
            ("NetInvestmentPropertiesPurchaseAndSale", -90m), ("NetInvestmentPurchaseAndSale", -90m), ("PurchaseOfInvestment", -90m));
        AddYear(report, Fy2024, ("DepreciationAndAmortization", 100m),
            ("NetInvestmentPropertiesPurchaseAndSale", -120m), ("NetInvestmentPurchaseAndSale", -120m), ("PurchaseOfInvestment", -120m));

        Assert.Equal(expected, YearOf(report, Fy2023).CapexPurchases);
    }

    [Fact]
    public void Years_WhenOnlyOneYearFilesInvestmentsAndItsCapexIsLarge_LeavesItsCapexAlone() {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("DepreciationAndAmortization", 100m), ("PurchaseOfPPE", -80m),
            ("NetInvestmentPropertiesPurchaseAndSale", -90m), ("NetInvestmentPurchaseAndSale", -90m), ("PurchaseOfInvestment", -90m));

        AssertCapex(OnlyYear(report), purchases: 80m, isNetOfSales: false, ppeSales: 0m);
    }

    [Theory]
    [InlineData(-120, -120, -119)] // the three keys differ
    [InlineData(-40, -40, -40)]    // under half of D&A
    [InlineData(-210, -210, -210)] // over twice D&A
    public void Years_WhenInvestmentPurchasesDontLookLikeCapex_LeavesTheYearWithoutCapex(int properties, int net, int purchase) {
        CompanyReport report = NewReport();
        AddYear(report, Fy2024, ("DepreciationAndAmortization", 100m), ("NetInvestmentPropertiesPurchaseAndSale", properties),
            ("NetInvestmentPurchaseAndSale", net), ("PurchaseOfInvestment", purchase));

        Assert.Null(OnlyYear(report).CapexPurchases);
    }

    [Fact]
    public void Years_WhenSeveralYears_PassesEachYearsOwnSalesUncapped() {
        // The median cap is the core's (W-4): the adapter passes each year's sales as reported.
        CompanyReport report = NewReport();
        AddYear(report, Fy2022, ("PurchaseOfPPE", -100m), ("SaleOfPPE", 1m));
        AddYear(report, Fy2023, ("PurchaseOfPPE", -100m), ("SaleOfPPE", 2m));
        AddYear(report, Fy2024, ("PurchaseOfPPE", -100m), ("SaleOfPPE", 500m));

        AssertCapex(YearOf(report, Fy2024), purchases: 100m, isNetOfSales: false, ppeSales: 500m);
    }
}
