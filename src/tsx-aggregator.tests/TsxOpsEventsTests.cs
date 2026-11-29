using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using tsx_ops;
using tsx_ops.Commands;
using tsx_ops.Events;

namespace tsx_aggregator.tests;

public class TsxOpsEventsTests {
    [Fact]
    public void Format_ShowsPendingAndStuckByTypeWithTotals() {
        string text = EventQueue.Format([
            new EventQueueRow(1, 3, 0, new DateTimeOffset(2026, 11, 21, 18, 13, 0, TimeSpan.Zero)),
            new EventQueueRow(4, 2, 1, new DateTimeOffset(2026, 11, 22, 1, 5, 0, TimeSpan.Zero)),
        ]);

        _ = text.Should().Be("""
            Event type        Pending  Stuck  Oldest pending (UTC)
            NewListedCompany        3      0  2026-11-21 18:13
            RawDataChanged          2      1  2026-11-22 01:05
            Total                   5      1
            Stuck: RawDataChanged for a delisted instrument or one without a current price row; the Aggregator skips these.

            """.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Format_EmptyQueue_ShowsZeroTotal() {
        _ = EventQueue.Format([]).Should().Contain("Total").And.NotContain("Stuck:");
    }

    [Fact]
    public async Task WaitUntilDrainedAsync_WhenPendingFallsToZero_ReadsUntilDrainedAndReportsEachPendingRead() {
        var reads = new Queue<List<EventQueueRow>>([
            [new EventQueueRow(4, 517, 0, null)],
            [new EventQueueRow(4, 12, 1, null)],
            [new EventQueueRow(4, 0, 1, null)],
        ]);
        var progress = new List<EventQueueProgress>();

        EventQueueWaitResult result = await EventQueue.WaitUntilDrainedAsync(
            _ => Task.FromResult(reads.Dequeue()), TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1), progress.Add, CancellationToken.None);

        Assert.True(result.Drained);
        Assert.Empty(reads);
        Assert.Equal(1, Assert.Single(result.Rows).Stuck);
        Assert.Equal([new EventQueueProgress(517, 0), new EventQueueProgress(12, 1)], progress);
    }

    [Fact]
    public async Task WaitUntilDrainedAsync_WhenOnlyStuckEventsRemain_IsDrainedAtOnce() {
        int loads = 0;

        EventQueueWaitResult result = await EventQueue.WaitUntilDrainedAsync(
            _ => { loads++; return Task.FromResult(new List<EventQueueRow> { new(4, 0, 3, null) }); },
            TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1), _ => Assert.Fail("no progress expected"), CancellationToken.None);

        Assert.True(result.Drained);
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task WaitUntilDrainedAsync_WhenEmptyQueue_IsDrained() {
        EventQueueWaitResult result = await EventQueue.WaitUntilDrainedAsync(
            _ => Task.FromResult(new List<EventQueueRow>()), TimeSpan.FromMilliseconds(1), TimeSpan.Zero, _ => { }, CancellationToken.None);

        Assert.True(result.Drained);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public async Task WaitUntilDrainedAsync_WhenTimeoutPasses_StopsNotDrainedWithTheLastRead() {
        int loads = 0;

        EventQueueWaitResult result = await EventQueue.WaitUntilDrainedAsync(
            _ => { loads++; return Task.FromResult(new List<EventQueueRow> { new(4, 9, 0, null) }); },
            TimeSpan.FromMilliseconds(1), TimeSpan.Zero, _ => { }, CancellationToken.None);

        Assert.False(result.Drained);
        Assert.Equal(1, loads);
        Assert.Equal(9, Assert.Single(result.Rows).Pending);
    }

    [Fact]
    public async Task WaitUntilDrainedAsync_WhenCancelledWhileWaiting_Throws() {
        using var cts = new CancellationTokenSource();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EventQueue.WaitUntilDrainedAsync(
            _ => { cts.Cancel(); return Task.FromResult(new List<EventQueueRow> { new(4, 1, 0, null) }); },
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), _ => { }, cts.Token));
    }

    [Theory]
    [InlineData("--timeout", "60")]
    [InlineData("extra")]
    public async Task RunAsync_WithBadArguments_ThrowsUsage(params string[] args) {
        // A connection string is configured, so the usage error comes from the arguments, before any connection
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["ConnectionStrings:tsx-scraper"] = "Host=127.0.0.1;Port=1;Database=none",
        }).Build();
        using OpsContext context = OpsContext.CreateForTests(configuration, new StringWriter());

        _ = await Assert.ThrowsAsync<UsageException>(() => new EventsCommand().RunAsync(args, context, CancellationToken.None));
    }
}
