using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using tsx_ops.Db;
using tsx_ops.Events;

namespace tsx_ops.Commands;

/// <summary>Read-only: the Aggregator's queue of unprocessed instrument events, by type.</summary>
internal sealed class EventsCommand : ICommand {
    private const string WaitFlag = "--wait";
    private const string TimeoutOption = "--timeout";
    private const int DefaultTimeoutSeconds = 600;
    private static readonly TimeSpan WaitInterval = TimeSpan.FromSeconds(5);

    public string Name => "events";

    public string Description => "Show the Aggregator's unprocessed event queue by type (read-only)";

    public string Usage => """
        Usage: tsx-ops events [--wait [--timeout <seconds>]] [--connection <cs>]

        Counts unprocessed instrument events by type: pending (the Aggregator will pick them up) and stuck (it
        won't: RawDataChanged for a delisted instrument or one without a current price row), with the oldest
        pending event. Read-only; safe while tsx-aggregator runs.

          --wait              Read the queue every 5 s until nothing is pending (stuck events don't count), with
                              progress on stderr, then print the table. Exit 1 if the timeout passes first.
          --timeout <s>       With --wait: give up after this many seconds (default 600)
          --connection <cs>   Override ConnectionStrings:tsx-scraper
        """;

    public async Task<int> RunAsync(string[] args, OpsContext context, CancellationToken ct) {
        ParsedArgs parsed = ParsedArgs.Parse(args, [ParsedArgs.ConnectionOption, TimeoutOption], [WaitFlag]);
        if (parsed.Positionals.Count > 0)
            throw new UsageException("events takes no arguments");
        bool wait = parsed.Has(WaitFlag);
        if (!wait && parsed.Get(TimeoutOption) is not null)
            throw new UsageException($"{TimeoutOption} needs {WaitFlag}");
        TimeSpan timeout = TimeSpan.FromSeconds(parsed.GetInt(TimeoutOption, DefaultTimeoutSeconds));

        string connectionString = context.GetConnectionString(parsed.Get(ParsedArgs.ConnectionOption));
        // Each read is its own read-only transaction, so a wait sees the Aggregator's progress
        Task<List<EventQueueRow>> Load(CancellationToken token) =>
            OpsDb.RunReadOnlyAsync(connectionString, context.StatementTimeoutSeconds,
                (conn, tx, innerToken) => EventQueue.LoadAsync(conn, tx, innerToken), token);

        if (!wait) {
            await context.Output.WriteAsync(EventQueue.Format(await Load(ct)));
            return ExitCodes.Ok;
        }

        ILogger logger = context.CreateLogger<EventsCommand>();
        EventQueueWaitResult result = await EventQueue.WaitUntilDrainedAsync(Load, WaitInterval, timeout,
            progress => logger.LogInformation("Waiting: {Pending} pending, {Stuck} stuck", progress.Pending, progress.Stuck), ct);
        await context.Output.WriteAsync(EventQueue.Format(result.Rows));
        if (result.Drained)
            return ExitCodes.Ok;
        logger.LogError("Still pending after {TimeoutSeconds} s", (int)timeout.TotalSeconds);
        return ExitCodes.Error;
    }
}
