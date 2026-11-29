using System.Collections.Generic;
using dbm_persistence;
using InnoAndLogic.Scoring.Data.Fx;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using tsx_aggregator.models;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// With a database, tsx-aggregator registers the shared core's FX rate reader that the request processor scores with
/// (Shared Scoring LLD 10.2, T7b2). The processor takes it as optional, so a missing registration would only show as
/// every conversion missing.
/// </summary>
public class FxRatesRegistrationTests {
    [Fact]
    public void AddFxRates_WhenGivenAConnectionString_RegistersTheRateReader() {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            [$"ConnectionStrings:{IDbmService.TsxScraperConnStringName}"] = "Host=127.0.0.1;Port=1;Database=none",
        }).Build();
        var services = new ServiceCollection();
        _ = services.AddSingleton(Options.Create(new ScoringOptions()));

        Program.AddFxRates(services, configuration);

        using ServiceProvider provider = services.BuildServiceProvider();
        _ = Assert.IsType<FxRateReader>(provider.GetService<IFxRateReader>());
    }
}
