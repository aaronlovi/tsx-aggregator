using System;
using Microsoft.Extensions.Logging;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// A failed instrument directory fetch is retried an hour later and the registry keeps its instruments, so one failure
/// is a warning; it is an error once the directory has not loaded for a day (Next Steps 3.9, item 2).
/// </summary>
public sealed class DirectoryFailureLevelTests {
    private static readonly DateTime LoadedUtc = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void DirectoryFailureLevel_WhenLoadedAnHourAgo_IsWarning() =>
        Assert.Equal(LogLevel.Warning, RawCollector.DirectoryFailureLevel(LoadedUtc, LoadedUtc.AddHours(1)));

    [Fact]
    public void DirectoryFailureLevel_WhenJustUnderADay_IsWarning() =>
        Assert.Equal(LogLevel.Warning, RawCollector.DirectoryFailureLevel(LoadedUtc, LoadedUtc.AddDays(1).AddSeconds(-1)));

    [Fact]
    public void DirectoryFailureLevel_WhenExactlyADay_IsError() =>
        Assert.Equal(LogLevel.Error, RawCollector.DirectoryFailureLevel(LoadedUtc, LoadedUtc.AddDays(1)));

    [Fact]
    public void DirectoryFailureLevel_WhenDaysAgo_IsError() =>
        Assert.Equal(LogLevel.Error, RawCollector.DirectoryFailureLevel(LoadedUtc, LoadedUtc.AddDays(3)));
}
