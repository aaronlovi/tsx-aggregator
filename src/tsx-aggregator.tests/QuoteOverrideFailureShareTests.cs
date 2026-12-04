using tsx_aggregator.Services;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// Yahoo has no price for some instruments the quote sheet shows as N/A, about 14% of them on a normal fetch, and each
/// is a warning. One error is logged when at least 10 were tried and more than half got no price (Next Steps 3.9, item 3).
/// </summary>
public sealed class QuoteOverrideFailureShareTests {
    [Theory]
    [InlineData(0, 0)]   // nothing tried
    [InlineData(42, 6)]  // a normal fetch
    [InlineData(20, 10)] // exactly half
    [InlineData(9, 9)]   // too few tried to say
    public void TooManyOverridesFailed_WhenFewTriedOrAtMostHalfFailed_IsFalse(int tried, int failed) =>
        Assert.False(GoogleSheetsService.TooManyOverridesFailed(tried, failed));

    [Theory]
    [InlineData(20, 11)] // just over half
    [InlineData(10, 6)]  // the fewest tried that can count
    [InlineData(42, 42)] // Yahoo down
    public void TooManyOverridesFailed_WhenAtLeastTenTriedAndMoreThanHalfFailed_IsTrue(int tried, int failed) =>
        Assert.True(GoogleSheetsService.TooManyOverridesFailed(tried, failed));
}
