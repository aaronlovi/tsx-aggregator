using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using InnoAndLogic.Scoring.Data.Fx;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Evaluation;
using InnoAndLogic.Scoring.Rules.Input;
using InnoAndLogic.Scoring.Rules.Options;
using tsx_aggregator.models;
using tsx_aggregator.shared;
using tsx_ops.Snapshots;
using Xunit;
using CoreFinancialGroup = InnoAndLogic.Scoring.Rules.Common.FinancialGroup;
using CoreCheckResult = InnoAndLogic.Scoring.Rules.Evaluation.CheckResult;
using MonthEnd = InnoAndLogic.Scoring.Rules.Common.MonthEnd;

namespace tsx_aggregator.tests;

/// <summary>
/// tsx-ops snapshot scores each company with the shared core (Shared Scoring LLD 14.1, T8b1): the stored figures
/// (--source processed) or the adapter and Aggregate on raw data (--source raw), Evaluate at the frozen price with the
/// month-end rates read in the command's transaction. The columns keep their meanings, so snapshots stay comparable.
/// </summary>
public class TsxOpsSnapshotScoringTests {
    private static readonly DateOnly Today = new(2026, 11, 29);
    private static readonly DateOnly RateDate = new(2026, 10, 30);

    private static readonly SnapshotInstrument Instrument = new(
        InstrumentId: 42, Exchange: "TSX", CompanySymbol: "ABC", CompanyName: "Abc Corp", InstrumentSymbol: "ABC",
        InstrumentName: "Abc Corp", PricePerShare: 10M, NumShares: 100_000_000, NumAnnualCashFlowReports: 5, Sector: null, Industry: null);

    /// <summary>USD → CAD 1.25 for the month-end before <see cref="Today"/>.</summary>
    internal static SnapshotScoring Scoring(EvaluationRules? rules = null) => new(
        rules ?? new EvaluationRules(),
        FxRateSnapshot.Create(MonthEnd.Target(Today), 7, [new FxRateRow(RateDate, "USD", "CAD", 1.25m, FxSources.BankOfCanada)]),
        Today);

    private static RoeResult Roe(decimal pct, params decimal[] yearPcts) {
        var years = new List<RoeYear>();
        for (int i = 0; i < yearPcts.Length; i++)
            years.Add(new RoeYear(new DateOnly(2025 - i, 12, 31), 150_000_000m, 1_000_000_000m, yearPcts[i]));
        return new RoeResult(pct, false, yearPcts.Length, 750_000_000m, 5_000_000_000m, years);
    }

    /// <summary>Passes all 16 at $10 a share and 100M shares (market cap 1B).</summary>
    private static CompanyFigures AllPass() => new() {
        ReportingCurrency = "CAD",
        NewestReportDate = new DateOnly(2026, 9, 30),
        HistoryYears = 5,
        NewestYearEnd = new DateOnly(2025, 12, 31),
        LatestBalanceSheetDate = new DateOnly(2026, 9, 30),
        Equity = 1_000_000_000m,
        BookValue = 1_000_000_000m,
        LongTermDebt = 100_000_000m,
        TotalDebt = 100_000_000m,
        LatestDividendsPaid = 0m,
        AverageNetCashFlow = 150_000_000m,
        AverageDividends = 0m,
        AverageOwnerEarnings = 150_000_000m,
        NetCashFlowYears = 5,
        OwnerEarningsYears = 5,
        RoeCashFlow = Roe(15m, 15m, 15m, 15m, 15m, 15m),
        RoeOwnerEarnings = Roe(15m, 15m, 15m, 15m, 15m, 15m),
        AdjustedRetainedEarnings = 500_000_000m,
        OldestRetainedEarnings = 100_000_000m,
    };

    private static decimal Number(Dictionary<string, string> row, string column) => decimal.Parse(row[column], CultureInfo.InvariantCulture);

    [Fact]
    public void Build_WhenAllChecksPass_ScoresSixteen() {
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, AllPass(), Scoring());

        Assert.Equal(SnapshotRowBuilder.StatusOk, row[Snapshot.StatusColumn]);
        Assert.Equal("16", row[Snapshot.ScoreColumn]);
        foreach (string check in SnapshotRowBuilder.CheckColumns)
            Assert.Equal("P", row[check]);
        Assert.Equal("0", row["na_count"]);
        Assert.Equal(new SortedSet<string>(SnapshotRowBuilder.Columns, StringComparer.Ordinal), new SortedSet<string>(row.Keys, StringComparer.Ordinal));
    }

    [Fact]
    public void Build_WhenGivenFigures_WritesEachColumnFromTheCore() {
        CompanyFigures figures = AllPass() with {
            CurrentDebt = 300_000_000m, TotalDebt = 400_000_000m, LatestOwnerEarnings = 40_000_000m, LatestDividendsPaid = 20_000_000m,
            AverageDividends = 50_000_000m, RoeOwnerEarnings = Roe(12m, 12m, 12m, 12m, 12m, 12m),
        };

        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, figures, Scoring());

        Assert.Equal("100000000", row["num_shares"]);
        Assert.Equal("1000000000", row["cur_total_shareholders_equity"]);
        Assert.Equal("1000000000", row["cur_book_value"]);
        Assert.Equal("100000000", row["cur_long_term_debt"]);
        Assert.Equal("300000000", row["cur_short_term_debt"]);
        Assert.Equal("150000000", row["average_net_cash_flow"]);
        Assert.Equal("150000000", row["average_owner_earnings"]);
        Assert.Equal("40000000", row["latest_owner_earnings"]);
        Assert.Equal("20000000", row["cur_dividends_paid"]);
        Assert.Equal("50000000", row["average_dividends_paid"]);
        Assert.Equal("500000000", row["cur_adjusted_retained_earnings"]);
        Assert.Equal("100000000", row["oldest_retained_earnings"]);
        Assert.Equal("5", row["num_annual_cash_flow_reports"]);
        Assert.Equal(0.4m, Number(row, "debt_to_equity"));
        Assert.Equal(1m, Number(row, "price_to_book"));
        Assert.Equal(0.4m, Number(row, "debt_to_book"));
        Assert.Equal(0.15m, Number(row, "roe_cf")); // a fraction, as in earlier snapshots
        Assert.Equal(0.12m, Number(row, "roe_oe"));
        Assert.Equal("5", row["roe_oe_years_above_10"]);
        Assert.Equal(20m, Number(row, "est_return_cf_pct")); // (150M + 50M) / 1B
        Assert.Equal(4m, Number(row, "est_return_oe_pct")); // the lower of 150M and 40M
        Assert.Equal(5m, Number(row, "max_price")); // 12.5 × 40M (the lower OE) / 100M shares
        Assert.Equal("CAD", row["reporting_currency"]);
        Assert.Equal("F", row["c07"]);
    }

    [Fact]
    public void Build_WhenAUsdReporterTradesInCad_ConvertsAtTheSnapshotRate() {
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, AllPass() with { ReportingCurrency = "USD" }, Scoring());

        Assert.Equal(1_250_000_000m, Number(row, "cur_book_value"));
        Assert.Equal(0.8m, Number(row, "price_to_book"));
        Assert.Equal("USD", row["reporting_currency"]);
    }

    [Fact]
    public void Build_WhenThereIsAnOverride_ConvertsFromTheOverride() {
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument with { ReportingCurrencyOverride = "USD" }, 100_000_000, AllPass(), Scoring());

        Assert.Equal(1_250_000_000m, Number(row, "cur_book_value"));
        Assert.Equal("USD", row["reporting_currency"]);
    }

    [Fact]
    public void Build_WhenTheRuleSettingsDiffer_UsesThem() {
        CompanyFigures figures = AllPass() with { RoeOwnerEarnings = Roe(12m, 20m, 5m, 20m, 5m, 20m) };

        Assert.Equal("F", SnapshotRowBuilder.Build(Instrument, 100_000_000, figures, Scoring())["c16"]);
        Assert.Equal("P", SnapshotRowBuilder.Build(Instrument, 100_000_000, figures, Scoring(new EvaluationRules { RoeConsistencyMinYears = 3 }))["c16"]);
    }

    [Fact]
    public void Build_WhenEquityIsMissing_WritesEmptyCellsAndNotAvailable() {
        CompanyFigures figures = AllPass() with { Equity = null, BookValue = null };

        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, figures, Scoring());

        Assert.Equal("", row["cur_total_shareholders_equity"]);
        Assert.Equal("", row["cur_book_value"]);
        Assert.Equal("", row["debt_to_equity"]);
        Assert.Equal("", row["max_price"]);
        foreach (string check in new[] { "c01", "c02", "c03", "c10" })
            Assert.Equal("N", row[check]);
        Assert.Equal("4", row["na_count"]);
    }

    [Fact]
    public void Build_WhenAFinancialCompany_FillsTheFinancialColumns() {
        CompanyFigures figures = AllPass() with {
            Group = CoreFinancialGroup.Bank,
            Financial = new FinancialFigures {
                AverageNetIncome = 150_000_000m, AverageEconomicEarnings = 140_000_000m, LowerEarnings = 140_000_000m,
                RoeNetIncome = Roe(15m, 15m, 15m, 15m), RoeEconomic = Roe(14m, 14m, 14m, 14m), Quality = 0.93m, BookMultiple = 1.6m,
                Payout = 0.3m, Growth = 0.08m, EquityToAssetsPct = 6m, TangibleCommonEquity = 1_000_000_000m,
            },
        };

        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, figures, Scoring());

        Assert.Equal("Bank", row["fin_group"]);
        Assert.Equal("150000000", row["fin_net_income"]);
        Assert.Equal("140000000", row["fin_economic_earnings"]);
        Assert.Equal("140000000", row["fin_lower_earnings"]);
        Assert.Equal(0.15m, Number(row, "fin_roe_ni"));
        Assert.Equal(0.14m, Number(row, "fin_roe_econ"));
        Assert.Equal(0.93m, Number(row, "fin_quality"));
        Assert.Equal(1.6m, Number(row, "fin_book_multiple"));
        Assert.Equal(0.3m, Number(row, "fin_payout"));
        Assert.Equal(0.08m, Number(row, "fin_book_growth"));
        Assert.Equal(6m, Number(row, "fin_equity_to_assets_pct"));
        Assert.Equal("1000000000", row["fin_tangible_common_equity"]);
        Assert.Equal("", row["debt_to_book"]); // the ordinary columns are null on a financial scorecard
    }

    [Fact]
    public void Build_WhenAnOrdinaryCompany_LeavesTheFinancialColumnsEmpty() {
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, AllPass(), Scoring());

        Assert.Equal("", row["fin_group"]);
        Assert.Equal("", row["fin_lower_earnings"]);
    }

    [Fact]
    public void Build_WhenTheCoreRefusesTheMarketInput_IsFailed() {
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument with { ReportingCurrencyOverride = "usd" }, 100_000_000, AllPass(), Scoring());

        Assert.Equal("failed:InvalidInput", row[Snapshot.StatusColumn]);
        Assert.Equal("", row[Snapshot.ScoreColumn]);
    }

    [Fact]
    public void Build_WhenGivenASectorAndIndustry_WritesThem() {
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument with { Sector = "Finance", Industry = "Insurance" }, 100_000_000, AllPass(), Scoring());

        Assert.Equal("Finance", row["sector"]);
        Assert.Equal("Insurance", row["industry"]);
        Assert.Equal("Finance", SnapshotRowBuilder.BuildUnreadable(Instrument with { Sector = "Finance" }, SnapshotRowBuilder.StatusInvalid)["sector"]);
    }

    // ---- The two sources ----

    private static string Stored(CompanyFigures? figures) {
        var report = new CompanyReport("ABC", "Abc Corp", "TSX", 100_000_000) { ScoringFigures = figures };
        return JsonSerializer.Serialize(report);
    }

    [Fact]
    public void FromProcessed_WhenTheReportHasFigures_ScoresThem() {
        Snapshot snapshot = SnapshotBuilder.FromProcessed([Instrument], new Dictionary<long, string> { [42] = Stored(AllPass()) }, Scoring());

        IReadOnlyDictionary<string, string> row = Assert.Single(snapshot.Rows);
        Assert.Equal(SnapshotRowBuilder.StatusOk, row[Snapshot.StatusColumn]);
        Assert.Equal("16", row[Snapshot.ScoreColumn]);
    }

    [Fact]
    public void FromProcessed_WhenTheReportHasNoFiguresOrAnUnknownVersion_IsRebuilding() {
        SnapshotInstrument newer = Instrument with { InstrumentId = 43, InstrumentSymbol = "NEW" };
        var processed = new Dictionary<long, string> {
            [42] = Stored(null),
            [43] = Stored(AllPass() with { Version = CompanyFigures.CurrentVersion + 1 }),
        };

        Snapshot snapshot = SnapshotBuilder.FromProcessed([Instrument, newer], processed, Scoring());

        foreach (IReadOnlyDictionary<string, string> row in snapshot.Rows) {
            Assert.Equal(SnapshotRowBuilder.StatusRebuilding, row[Snapshot.StatusColumn]);
            Assert.Equal("", row[Snapshot.ScoreColumn]);
        }
    }

    [Fact]
    public void FromProcessed_WhenAReportIsUnreadable_RecordsItInsteadOfDroppingIt() {
        SnapshotInstrument missingField = Instrument with { InstrumentId = 1, InstrumentSymbol = "AAA" };
        SnapshotInstrument badFigures = Instrument with { InstrumentId = 2, InstrumentSymbol = "BBB" };
        SnapshotInstrument noReport = Instrument with { InstrumentId = 3, InstrumentSymbol = "CCC" };
        var processed = new Dictionary<long, string> {
            [1] = "{\"Other\": 1}", // no share count
            [2] = Stored(AllPass()).Replace("\"HistoryYears\":5", "\"HistoryYears\":\"five\"", StringComparison.Ordinal),
        };

        Snapshot snapshot = SnapshotBuilder.FromProcessed([badFigures, noReport, missingField], processed, Scoring());

        var statuses = new List<string>();
        foreach (IReadOnlyDictionary<string, string> row in snapshot.Rows)
            statuses.Add(row[Snapshot.SymbolColumn] + "=" + row[Snapshot.StatusColumn]);
        Assert.Equal(["AAA=" + SnapshotRowBuilder.StatusInvalid, "BBB=error:JsonException", "CCC=" + SnapshotBuilder.StatusNoProcessedReport], statuses);
    }

    [Fact]
    public void FromRaw_WhenGivenRawReports_ScoresThemWithTheAdapterAndTheCore() {
        var reports = new List<CurrentInstrumentRawDataReportDto>();
        long id = 1;
        foreach (int year in new[] { 2022, 2023, 2024, 2025 }) {
            var date = new DateOnly(year, 12, 31);
            reports.Add(new(id++, 42, (int)Constants.ReportTypes.CashFlow, (int)Constants.ReportPeriodTypes.Annual,
                "{\"OperatingCashFlow\":100,\"NetIncomeFromContinuingOperations\":80,\"ChangesInCash\":5,\"PurchaseOfPPE\":-20}", date));
            reports.Add(new(id++, 42, (int)Constants.ReportTypes.IncomeStatement, (int)Constants.ReportPeriodTypes.Annual,
                "{\"NetIncomeCommonStockholders\":80,\"DilutedEPS\":0.8,\"DilutedAverageShares\":100}", date));
            reports.Add(new(id++, 42, (int)Constants.ReportTypes.BalanceSheet, (int)Constants.ReportPeriodTypes.Annual,
                "{\"StockholdersEquity\":1000,\"RetainedEarnings\":500,\"CURRENCY\":\"USD\"}", date));
        }

        Snapshot snapshot = SnapshotBuilder.FromRaw([Instrument], new Dictionary<long, List<CurrentInstrumentRawDataReportDto>> { [42] = reports }, Scoring());

        IReadOnlyDictionary<string, string> row = Assert.Single(snapshot.Rows);
        Assert.Equal(SnapshotRowBuilder.StatusOk, row[Snapshot.StatusColumn]);
        Assert.Equal("USD", row["reporting_currency"]);
        Assert.Equal(1_250m, Number(new Dictionary<string, string>(row), "cur_total_shareholders_equity")); // 1000 USD at 1.25
    }

    [Fact]
    public void RateCurrencies_WhenAsked_AreTheStoredSeriesAndCad() {
        Assert.Contains("CAD", SnapshotBuilder.RateCurrencies);
        foreach (string currency in FxRateRefresher.DefaultCurrencies)
            Assert.Contains(currency, SnapshotBuilder.RateCurrencies);
    }

    // T9: the scorecard, the rate and check 16 on either scorecard

    [Fact]
    public void Build_WhenAUsdReporterTradesInCad_RecordsTheScorecardAndTheRate() {
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, AllPass() with { ReportingCurrency = "USD" }, Scoring());

        Assert.Equal("Ordinary", row["scorecard"]);
        Assert.Equal("CAD", row["display_currency"]);
        Assert.Equal("1.25", row["fx_rate"]);
        Assert.Equal("2026-10-30", row["fx_rate_date"]);
        Assert.Equal("boc", row["fx_rate_source"]);
        Assert.Equal("false", row["fx_missing"]);
    }

    [Fact]
    public void Build_WhenNotConverted_LeavesTheRateEmpty() {
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, AllPass(), Scoring());

        Assert.Equal("CAD", row["display_currency"]);
        Assert.Equal("", row["fx_rate"]);
        Assert.Equal("", row["fx_rate_date"]);
        Assert.Equal("", row["fx_rate_source"]);
        Assert.Equal("false", row["fx_missing"]);
    }

    [Fact]
    public void Build_WhenTheRateIsMissing_SaysSoAndKeepsTheReportingCurrency() {
        // The snapshot has no AUD rate
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, AllPass() with { ReportingCurrency = "AUD" }, Scoring());

        Assert.Equal("true", row["fx_missing"]);
        Assert.Equal("AUD", row["display_currency"]);
        Assert.Equal("", row["fx_rate"]);
    }

    [Fact]
    public void Build_WhenOrdinary_WritesCheck16sFigureAndThreshold() {
        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, AllPass(), Scoring());

        Assert.Equal("5", row["c16_figure"]);
        Assert.Equal("≥ 4 of 5 years ≥ 10%", row["c16_threshold"]);
        Assert.Equal(row["roe_oe_years_above_10"], row["c16_figure"]);
    }

    [Fact]
    public void Build_WhenAFinancialCompany_WritesItsScorecardAndItsCheck16() {
        CompanyFigures figures = AllPass() with {
            Group = CoreFinancialGroup.Insurer,
            Financial = new FinancialFigures {
                AverageNetIncome = 150_000_000m, AverageEconomicEarnings = 140_000_000m, LowerEarnings = 140_000_000m,
                RoeNetIncome = Roe(15m, 15m, 15m, 15m), RoeEconomic = Roe(14m, 14m, 9m, 14m), Quality = 0.93m, BookMultiple = 1.6m,
                Payout = 0.3m, Growth = 0.08m, EquityToAssetsPct = 6m, TangibleCommonEquity = 1_000_000_000m,
                ConsistencyYears = 5, ConsistencyPassingYears = 4,
            },
        };
        MarketInput market = ScoringMarket.Build(figures, Instrument.InstrumentSymbol, Instrument.PricePerShare, 100_000_000, null, Today, Scoring().Rates.Get);
        CoreCheckResult check16 = Evaluator.Evaluate(figures, market, new EvaluationRules()).Value!.Checks[15];

        Dictionary<string, string> row = SnapshotRowBuilder.Build(Instrument, 100_000_000, figures, Scoring());

        Assert.Equal("Insurer", row["scorecard"]);
        Assert.Equal("4", row["c16_figure"]);
        Assert.Equal(4m, check16.Figure);
        Assert.Equal(check16.Threshold, row["c16_threshold"]);
        Assert.NotEqual("", row["c16_threshold"]);
        Assert.Equal("", row["roe_oe_years_above_10"]); // the ordinary column stays empty, as before
    }
}
