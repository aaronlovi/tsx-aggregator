using System.Collections.Generic;
using System.Threading.Tasks;
using dbm_persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// tsx-aggregator's start-up migrations also create the shared scoring core's schema (Shared Scoring LLD 14.1, T3a):
/// tsx's own migrations first, then <c>scoring_shared</c> with its own Evolve changelog.
/// </summary>
public sealed class SharedSchemaStartupSqlTests : IClassFixture<PostgresTestDatabase> {
    private readonly PostgresTestDatabase _db;

    public SharedSchemaStartupSqlTests(PostgresTestDatabase db) => _db = db;

    [PostgresTheory]
    [InlineData("public", "instruments")]
    [InlineData("public", "changelog")]
    [InlineData("scoring_shared", "fx_rates")]
    [InlineData("scoring_shared", "changelog")]
    public async Task Up_WhenRunAtStartup_CreatesTsxAndSharedTables(string schema, string table) {
        object? count = await _db.Scalar(
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = @schema AND table_name = @table",
            ("schema", schema), ("table", table));

        Assert.Equal(1L, count);
    }

    [PostgresFact]
    public async Task Up_WhenRunAgain_AppliesNothingNew() {
        object? before = await _db.Scalar("SELECT count(*) FROM scoring_shared.changelog");
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:tsx-scraper"] = _db.ConnectionString,
            ["DatabaseSchema"] = "public",
        }).Build();
        ServiceProvider services = new ServiceCollection()
            .AddSingleton(config)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .BuildServiceProvider();

        new DbMigrations(services).Up(); // a second start-up

        Assert.Equal(before, await _db.Scalar("SELECT count(*) FROM scoring_shared.changelog"));
    }
}
