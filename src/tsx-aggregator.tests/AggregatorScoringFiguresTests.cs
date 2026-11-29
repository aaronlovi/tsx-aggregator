using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using dbm_persistence;
using InnoAndLogic.Scoring.Rules.Aggregation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using tsx_aggregator.Aggregated;
using tsx_aggregator.models;
using tsx_aggregator.shared;
using Xunit;
using CoreFinancialGroup = InnoAndLogic.Scoring.Rules.Common.FinancialGroup;

namespace tsx_aggregator.tests;

/// <summary>
/// The Aggregator stores the shared core's figures with each processed report (Shared Scoring LLD 14.1, T6a), as
/// <see cref="CompanyReport.ScoringFigures"/>, beside the old fields that today's readers use until T11.
/// </summary>
public class AggregatorScoringFiguresTests {
    private readonly Mock<IDbmService> _dbm = new(MockBehavior.Strict);
    private readonly List<ProcessedInstrumentReportDto> _stored = new();

    public AggregatorScoringFiguresTests() {
        _ = _dbm.Setup(x => x.InsertProcessedCompanyReport(It.IsAny<ProcessedInstrumentReportDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ProcessedInstrumentReportDto dto, CancellationToken _) => {
                _stored.Add(dto);
                return Result.SUCCESS;
            });
        _ = _dbm.Setup(x => x.MarkInstrumentEventAsProcessed(It.IsAny<InstrumentEventExDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.SUCCESS);
    }

    private Aggregator BuildAggregator() {
        var services = new ServiceCollection();
        _ = services.AddSingleton<ILogger<Aggregator>>(new NullLogger<Aggregator>());
        _ = services.AddSingleton<ILogger<AggregatorFsm>>(new NullLogger<AggregatorFsm>());
        _ = services.AddSingleton(_dbm.Object);
        return new Aggregator(services.BuildServiceProvider());
    }

    private static InstrumentEventExDto Event(string symbol, string? sector, string? industry) =>
        new(new InstrumentEventDto(1, DateTimeOffset.UtcNow, (int)Constants.CompanyEventTypes.RawDataChanged, IsProcessed: false),
            InstrumentSymbol: symbol, InstrumentName: symbol + " Inc", Exchange: Constants.TsxExchange, PricePerShare: 10m, NumShares: 100,
            Sector: sector, Industry: industry);

    /// <summary>Three annual sets for instrument 1; the balance sheets carry <paramref name="currency"/>.</summary>
    private void GivenThreeYears(string currency = "CAD") {
        var reports = new List<CurrentInstrumentRawDataReportDto>();
        long id = 1;
        foreach (int year in new[] { 2022, 2023, 2024 }) {
            var date = new DateOnly(year, 12, 31);
            reports.Add(new(id++, 1, (int)Constants.ReportTypes.CashFlow, (int)Constants.ReportPeriodTypes.Annual,
                "{\"OperatingCashFlow\":100,\"NetIncomeFromContinuingOperations\":80,\"ChangesInCash\":5,\"PurchaseOfPPE\":-20}", date));
            reports.Add(new(id++, 1, (int)Constants.ReportTypes.IncomeStatement, (int)Constants.ReportPeriodTypes.Annual,
                "{\"NetIncomeCommonStockholders\":80,\"DilutedEPS\":0.8,\"DilutedAverageShares\":100}", date));
            reports.Add(new(id++, 1, (int)Constants.ReportTypes.BalanceSheet, (int)Constants.ReportPeriodTypes.Annual,
                $"{{\"StockholdersEquity\":{900 + year % 10 * 50},\"RetainedEarnings\":300,\"CURRENCY\":\"{currency}\"}}", date));
        }
        _ = _dbm.Setup(x => x.GetCurrentInstrumentReports(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Result.SUCCESS, (IReadOnlyList<CurrentInstrumentRawDataReportDto>)reports));
    }

    private static JsonElement StoredFigures(ProcessedInstrumentReportDto stored) =>
        JsonDocument.Parse(stored.SerializedReport).RootElement.GetProperty(nameof(CompanyReport.ScoringFigures));

    [Fact]
    public async Task ProcessInstrumentEvent_WhenAnOrdinaryCompanyChanges_StoresTheCoresFiguresBesideTheOldFields() {
        GivenThreeYears();

        Assert.True(await BuildAggregator().ProcessInstrumentEvent(Event("ABC", "Energy", "Oil"), CancellationToken.None));

        ProcessedInstrumentReportDto stored = Assert.Single(_stored);
        JsonElement figures = StoredFigures(stored);
        Assert.Equal(CompanyFigures.CurrentVersion, figures.GetProperty("Version").GetInt32());
        Assert.Equal("None", figures.GetProperty("Group").GetString());
        Assert.Equal("CAD", figures.GetProperty("ReportingCurrency").GetString());
        Assert.Equal(80m, figures.GetProperty("AverageOwnerEarnings").GetDecimal());
        Assert.True(JsonDocument.Parse(stored.SerializedReport).RootElement.TryGetProperty("AverageOwnerEarnings", out _)); // the old field stays
    }

    [Fact]
    public async Task ProcessInstrumentEvent_WhenTheSectorMapsToAGroup_StoresItsGroupAndFinancialFigures() {
        GivenThreeYears();

        _ = await BuildAggregator().ProcessInstrumentEvent(Event("ABC", "Finance", "Banking"), CancellationToken.None);

        JsonElement figures = StoredFigures(Assert.Single(_stored));
        Assert.Equal("Bank", figures.GetProperty("Group").GetString());
        Assert.Equal(JsonValueKind.Object, figures.GetProperty("Financial").ValueKind);
    }

    [Fact]
    public async Task ProcessInstrumentEvent_WhenTheCoreRejectsTheInput_StoresTheReportWithoutFigures() {
        // A malformed currency tag fails the core's validation: the old fields are still stored, the figures are not.
        GivenThreeYears(currency: "C$");

        Assert.True(await BuildAggregator().ProcessInstrumentEvent(Event("ABC", null, null), CancellationToken.None));

        Assert.Equal(JsonValueKind.Null, StoredFigures(Assert.Single(_stored)).ValueKind);
    }

    [Fact]
    public async Task ScoringFigures_WhenStoredAndReadBack_AreTheSameFigures() {
        // T7 reads them back from the stored JSON: the round trip must keep every figure.
        GivenThreeYears();
        _ = await BuildAggregator().ProcessInstrumentEvent(Event("ABC", "Finance", "Insurance"), CancellationToken.None);
        string storedFigures = StoredFigures(Assert.Single(_stored)).GetRawText();

        CompanyFigures? readBack = JsonSerializer.Deserialize<CompanyFigures>(storedFigures);

        Assert.NotNull(readBack);
        Assert.Equal(CoreFinancialGroup.Insurer, readBack!.Group);
        Assert.Equal(storedFigures, JsonSerializer.Serialize(readBack));
    }
}
