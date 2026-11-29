using System;
using tsx_aggregator.shared;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>The shared yyyy-MM-dd helpers (Utilities.ToIsoDate, TryParseIsoDate).</summary>
public class IsoDateTests {
    [Fact]
    public void ToIsoDate_WhenGivenADate_WritesYearMonthDayWithZeros() =>
        Assert.Equal("2021-09-01", Utilities.ToIsoDate(new DateOnly(2021, 9, 1)));

    [Theory]
    [InlineData("2026-11-29")]
    [InlineData(" 2026-11-29 ")]
    public void TryParseIsoDate_WhenGivenYearMonthDay_ParsesIt(string text) {
        Assert.True(Utilities.TryParseIsoDate(text, out DateOnly date));
        Assert.Equal(new DateOnly(2026, 11, 29), date);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("29/11/2026")]
    [InlineData("2026-13-01")]
    [InlineData("2026-11-29T00:00")]
    [InlineData("2026-1-9")]
    public void TryParseIsoDate_WhenNotYearMonthDay_Fails(string? text) =>
        Assert.False(Utilities.TryParseIsoDate(text, out _));
}
