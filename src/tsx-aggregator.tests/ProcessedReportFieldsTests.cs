using System;
using System.Collections.Generic;
using System.Text.Json;
using tsx_aggregator.models;
using Xunit;

namespace tsx_aggregator.tests;

public class ProcessedReportFieldsTests {
    /// <summary>A report stored before T11: the old figure fields beside the two still read.</summary>
    private const string OldReportJson = """
        {
          "CurNumShares": 1000.5,
          "CurTotalShareholdersEquity": 500.5,
          "CurGoodwill": 10.4,
          "AverageNetCashFlow": 50,
          "RoeCashFlowEquity": "not a number",
          "Financial": { "Years": [] },
          "ReportingCurrency": "USD"
        }
        """;

    [Fact]
    public void TryParse_WhenOnlyTheShareCountIsStored_ReadsIt() {
        bool ok = ProcessedReportFields.TryParse("""{ "CurNumShares": 1234 }""", out ProcessedReportFields? fields);

        Assert.True(ok);
        Assert.Equal(new ProcessedReportFields(1234, null), fields);
    }

    [Fact]
    public void TryParse_WhenOldFigureFieldsAreStored_IgnoresThemAndRoundsSharesHalfToEven() {
        bool ok = ProcessedReportFields.TryParse(OldReportJson, out ProcessedReportFields? fields);

        Assert.True(ok);
        Assert.Equal(new ProcessedReportFields(1000, "USD"), fields);
    }

    [Theory]
    [InlineData("""{ "Other": 1 }""")]
    [InlineData("""{ "CurNumShares": null }""")]
    [InlineData("""{ "CurNumShares": "1000" }""")]
    public void TryParse_WhenTheShareCountIsMissingOrNotANumber_ReturnsFalse(string json) {
        bool ok = ProcessedReportFields.TryParse(json, out ProcessedReportFields? fields);

        Assert.False(ok);
        Assert.Null(fields);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("840")]
    public void TryParse_WhenTheReportingCurrencyIsNotAString_ReadsNull(string stored) {
        bool ok = ProcessedReportFields.TryParse($$"""{ "CurNumShares": 1, "ReportingCurrency": {{stored}} }""", out ProcessedReportFields? fields);

        Assert.True(ok);
        Assert.Null(fields!.ReportingCurrency);
    }

    [Fact]
    public void TryParse_WhenTheShareCountDoesNotFitInALong_Throws() {
        // Callers rely on this throwing so that they log and skip the company.
        string json = $$"""{ "CurNumShares": {{decimal.MinValue}} }""";

        _ = Assert.Throws<OverflowException>(() => ProcessedReportFields.TryParse(json, out _));
    }

    [Fact]
    public void TryParse_WhenTheReportIsNotJson_Throws() {
        _ = Assert.ThrowsAny<JsonException>(() => ProcessedReportFields.TryParse("not json", out _));
    }

    [Fact]
    public void TryParse_WhenGivenASerializedCompanyReport_ReadsItsShareCountAndCurrency() {
        // Guards the field names against renames in CompanyReport.
        var report = new CompanyReport("ABC", "Abc Corp", "TSX", curNumShares: 1234);
        var yearEnd = new DateOnly(2025, 12, 31);
        report.AddAnnualBalanceSheet(yearEnd, new RawReportDataMap { Currency = "USD", ["StockholdersEquity"] = 500 });
        report.AddAnnualCashFlowStatement(yearEnd, new RawReportDataMap { ["NetIncomeFromContinuingOperations"] = 50 });
        report.AddAnnualIncomeStatement(yearEnd, new RawReportDataMap { ["NetIncomeContinuousOperations"] = 50 });
        report.ProcessReports(new List<string>());

        bool ok = ProcessedReportFields.TryParse(JsonSerializer.Serialize(report), out ProcessedReportFields? fields);

        Assert.True(ok);
        Assert.Equal(new ProcessedReportFields(1234, "USD"), fields);
    }

    [Fact]
    public void SerializedCompanyReport_WhenSerialized_HasNoUnusedComputedCopies() {
        // Ratios, est. book values and max price live only in the core's figures and score (decision 22).
        var report = new CompanyReport("ABC", "Abc Corp", "TSX", curNumShares: 1234);
        report.ProcessReports(new List<string>());

        string json = JsonSerializer.Serialize(report);

        Assert.DoesNotContain("MaxPrice", json, StringComparison.Ordinal);
        Assert.DoesNotContain("EstimatedNextYearBookValue", json, StringComparison.Ordinal);
        Assert.DoesNotContain("DebtToEquityRatio", json, StringComparison.Ordinal);
        Assert.DoesNotContain("LongTermDebtToBookRatio", json, StringComparison.Ordinal);
        Assert.DoesNotContain("DidAdjustedRetainedEarningsIncrease", json, StringComparison.Ordinal);
    }
}
