using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.Configuration;
using Npgsql;
using tsx_ops;

namespace tsx_aggregator.tests;

public class TsxOpsContextTests {
    private const string Configured = "Host=db.test;Port=5433;Username=ops;Password=secret;Database=postgres";

    private static OpsContext Create() =>
        OpsContext.CreateForTests(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:tsx-scraper"] = Configured,
        }).Build(), new StringWriter());

    [Fact]
    public void GetConnectionString_WithDatabase_ReplacesOnlyTheDatabase() {
        using OpsContext context = Create();

        var built = new NpgsqlConnectionStringBuilder(context.GetConnectionString(null, "restore_check"));

        Assert.Equal("restore_check", built.Database);
        Assert.Equal("db.test", built.Host);
        Assert.Equal(5433, built.Port);
        Assert.Equal("ops", built.Username);
        Assert.Equal("secret", built.Password);
        Assert.Equal(OpsContext.ApplicationName, built.ApplicationName);
    }

    [Fact]
    public void GetConnectionString_WithDatabaseAndOverride_ReplacesTheOverridesDatabase() {
        using OpsContext context = Create();

        var built = new NpgsqlConnectionStringBuilder(
            context.GetConnectionString("Host=other.test;Username=u;Password=p;Database=live", "copy"));

        Assert.Equal("copy", built.Database);
        Assert.Equal("other.test", built.Host);
    }

    [Fact]
    public void GetConnectionString_WithoutDatabase_KeepsTheConfiguredDatabase() {
        using OpsContext context = Create();

        Assert.Equal("postgres", new NpgsqlConnectionStringBuilder(context.GetConnectionString(null, null)).Database);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void GetConnectionString_WithBlankDatabase_ThrowsUsage(string database) {
        using OpsContext context = Create();

        _ = Assert.Throws<UsageException>(() => context.GetConnectionString(null, database));
    }
}
