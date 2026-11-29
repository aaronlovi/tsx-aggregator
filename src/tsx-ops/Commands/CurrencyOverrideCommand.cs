using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using tsx_aggregator.Services;

namespace tsx_ops.Commands;

/// <summary>
/// Shows, sets and clears a company's reporting currency where TMX's CURRENCY tag is wrong (code review X1; HMMC reports
/// in USD, its quarterly sheets say CAD), through tsx-aggregator's AdminService. Changes are dry runs unless --execute.
/// </summary>
internal sealed class CurrencyOverrideCommand : ICommand {
    private const string ExecuteFlag = "--execute";
    private const string GrpcOption = "--grpc";
    private const string ReasonOption = "--reason";

    private readonly Func<Uri, AdminService.AdminServiceClient> _clientFactory;

    public CurrencyOverrideCommand() : this(address => new AdminService.AdminServiceClient(GrpcChannel.ForAddress(address))) { }

    internal CurrencyOverrideCommand(Func<Uri, AdminService.AdminServiceClient> clientFactory) => _clientFactory = clientFactory;

    public string Name => "currency-override";

    public string Description => "Show, set or clear a company's reporting currency where TMX's tag is wrong (changes need --execute)";

    public string Usage => """
        Usage: tsx-ops currency-override show [--grpc <url>]
               tsx-ops currency-override set <symbol> <currency> --reason <text> [--execute] [--grpc <url>]
               tsx-ops currency-override clear <symbol> [--execute] [--grpc <url>]

        The currency a company's figures are converted from before scoring (code review X1), where TMX's CURRENCY tag
        on its sheets is wrong. Check the company's filings first. Talks to tsx-aggregator over gRPC, so it must be
        running. A change applies the next time the company's report is read: no rebuild.

          show                List the overrides
          set                 Set <symbol>'s reporting currency: CAD or one of the eight FX series (see fx-refresh)
          clear               Remove <symbol>'s override: TMX's tag is used again
          --reason <text>     Required with set: where the currency was checked
          --execute           Apply the change. Without it, set and clear only report what they would do
          --grpc <url>        tsx-aggregator gRPC address (default: Ops:AggregatorGrpcUrl, http://localhost:7001)
        """;

    public async Task<int> RunAsync(string[] args, OpsContext context, CancellationToken ct) {
        ParsedArgs parsed = ParsedArgs.Parse(args, [GrpcOption, ReasonOption], [ExecuteFlag]);
        if (parsed.Positionals.Count == 0)
            throw new UsageException("currency-override needs a subcommand: show, set or clear");

        string subcommand = parsed.Positionals[0];
        int count = parsed.Positionals.Count;
        string? reason = parsed.Get(ReasonOption);
        _ = subcommand switch {
            "show" when count == 1 => true,
            "set" when count == 3 && !string.IsNullOrWhiteSpace(reason) => true,
            "clear" when count == 2 => true,
            "set" when count == 3 => throw new UsageException("set needs --reason <text>: where the currency was checked"),
            "show" => throw new UsageException("show takes no arguments"),
            "set" => throw new UsageException("set needs <symbol> <currency>"),
            "clear" => throw new UsageException("clear needs <symbol>"),
            _ => throw new UsageException($"Unknown subcommand '{subcommand}'"),
        };

        Uri address = context.GetAggregatorGrpcUrl(parsed.Get(GrpcOption));
        AdminService.AdminServiceClient client = _clientFactory(address);
        ILogger logger = context.CreateLogger<CurrencyOverrideCommand>();
        try {
            return subcommand == "show"
                ? await ShowAsync(client, context, ct)
                : await SetAsync(client, context, logger, parsed.Positionals[1].ToUpperInvariant(),
                    subcommand == "set" ? parsed.Positionals[2].ToUpperInvariant() : string.Empty, reason ?? string.Empty, parsed.Has(ExecuteFlag), ct);
        } catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded) {
            logger.LogError("Cannot reach tsx-aggregator at {Address}: {Detail}. Is it running?", address, ex.Status.Detail);
            return ExitCodes.Error;
        }
    }

    private static async Task<int> ShowAsync(AdminService.AdminServiceClient client, OpsContext context, CancellationToken ct) {
        GetCurrencyOverridesReply reply = await client.GetCurrencyOverridesAsync(new GetCurrencyOverridesRequest(), cancellationToken: ct);
        if (!reply.Success) {
            await context.Output.WriteLineAsync($"Error: {reply.ErrorMessage}");
            return ExitCodes.Error;
        }
        if (reply.Overrides.Count == 0) {
            await context.Output.WriteLineAsync("No reporting-currency overrides: TMX's tags are used.");
            return ExitCodes.Ok;
        }
        foreach (CurrencyOverride o in reply.Overrides) {
            string since = o.CreatedDate.ToDateTimeOffset().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
            await context.Output.WriteLineAsync($"{o.InstrumentSymbol} {o.Currency} (set {since}): {o.Reason}");
        }
        return ExitCodes.Ok;
    }

    private static async Task<int> SetAsync(AdminService.AdminServiceClient client, OpsContext context, ILogger logger,
        string symbol, string currency, string reason, bool execute, CancellationToken ct) {

        if (execute)
            logger.LogWarning("Setting {Symbol}'s reporting currency override to {Currency}", symbol, currency.Length == 0 ? "(none)" : currency);
        SetCurrencyOverrideReply reply = await client.SetCurrencyOverrideAsync(new SetCurrencyOverrideRequest {
            InstrumentSymbol = symbol, Currency = currency, Reason = reason, Execute = execute,
        }, cancellationToken: ct);
        if (!reply.Success) {
            await context.Output.WriteLineAsync($"Error: {reply.ErrorMessage}");
            return ExitCodes.Error;
        }

        string from = reply.PreviousCurrency.Length == 0 ? "none (TMX's tag)" : reply.PreviousCurrency;
        string to = currency.Length == 0 ? "none (TMX's tag)" : currency;
        if (!execute) {
            await context.Output.WriteLineAsync($"Dry run: would change {symbol}'s reporting currency override from {from} to {to}. Re-run with --execute to apply.");
        } else if (!reply.Executed) {
            await context.Output.WriteLineAsync($"{symbol} has no override; nothing to clear.");
        } else {
            await context.Output.WriteLineAsync(currency.Length == 0
                ? $"{symbol}'s override cleared (was {from}): TMX's tag is used from the next read of its report."
                : $"{symbol}'s reporting currency is now {currency} (was {from}), from the next read of its report.");
        }
        return ExitCodes.Ok;
    }
}
