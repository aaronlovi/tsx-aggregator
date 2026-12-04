using System;
using tsx_aggregator.models;
using tsx_aggregator.Raw;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// The registry remembers a successful scrape, so an instrument scraped for the first time since start-up counts as one
/// that used to scrape when it later fails (Next Steps 3.9, item 4).
/// </summary>
public sealed class RegistryMarkScrapedTests {
    private static readonly DateTimeOffset Scraped = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MarkScraped_WhenTheInstrumentIsRegistered_SetsItsLastScrapedDate() {
        Registry registry = TestDataFactory.CreateRegistryWithInstruments(("AAA", "AAA", "TSX"), ("BBB", "BBB", "TSX"));
        var key = new InstrumentKey("AAA", "AAA", "TSX");

        registry.MarkScraped(key, Scraped);

        Assert.Equal(Scraped, registry.GetInstrument(key)!.LastScrapedDate);
        Assert.Null(registry.GetInstrument(new InstrumentKey("BBB", "BBB", "TSX"))!.LastScrapedDate);
        Assert.Equal(2, registry.NumInstruments);
    }

    [Fact]
    public void MarkScraped_WhenTheInstrumentIsNotRegistered_ChangesNothing() {
        Registry registry = TestDataFactory.CreateRegistryWithInstruments(("AAA", "AAA", "TSX"));

        registry.MarkScraped(new InstrumentKey("ZZZ", "ZZZ", "TSX"), Scraped);

        Assert.Equal(1, registry.NumInstruments);
        Assert.Null(registry.GetInstrument(new InstrumentKey("ZZZ", "ZZZ", "TSX")));
    }
}
