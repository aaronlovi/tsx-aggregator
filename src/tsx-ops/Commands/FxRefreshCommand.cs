using System;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using tsx_aggregator.Services;

namespace tsx_ops.Commands;

/// <summary>
/// Fetches FX rates against CAD into scoring_shared.fx_rates through tsx-aggregator's AdminService (Shared Scoring LLD
/// 14.1, T3c): the backfill from 2021-09-01, or a gap the FX service's 10-day lookback missed. A dry run (fetched, not
/// stored) unless --execute.
/// </summary>
internal sealed class FxRefreshCommand : ICommand {
    private const string ExecuteFlag = "--execute";
    private const string GrpcOption = "--grpc";
    private const string FromOption = "--from";
    private const string ToOption = "--to";
    private const string CurrenciesOption = "--currencies";

    private readonly Func<Uri, AdminService.AdminServiceClient> _clientFactory;

    public FxRefreshCommand() : this(address => new AdminService.AdminServiceClient(GrpcChannel.ForAddress(address))) { }

    internal FxRefreshCommand(Func<Uri, AdminService.AdminServiceClient> clientFactory) => _clientFactory = clientFactory;

    public string Name => "fx-refresh";

    public string Description => "Fetch FX rates into scoring_shared.fx_rates: the backfill, or a gap (needs --execute)";

    public string Usage => """
        Usage: tsx-ops fx-refresh [--from yyyy-MM-dd] [--to yyyy-MM-dd] [--currencies USD,EUR,...] [--execute] [--grpc <url>]

        Fetches daily FX rates against CAD from the Bank of Canada (Frankfurter, the ECB's rates, for a currency it fails
        for) into scoring_shared.fx_rates, through tsx-aggregator, which must be running. Stored rates are never changed,
        so a repeated or overlapping run only adds what is missing. The FX service fetches the last 10 days every 6 hours;
        this is for the backfill and for longer gaps. It runs even while the FX service is paused (a pause stops only
        the scheduled fetches) or not running in that process.

          --from <date>       First day (default 2021-09-01, the backfill start)
          --to <date>         Last day (default today, UTC)
          --currencies <list> Comma-separated ISO codes (default the eight both consumers need: USD EUR AUD GBP BRL KRW CNY HKD)
          --execute           Store the rates. Without it, the rates are fetched and counted, not stored
          --grpc <url>        tsx-aggregator gRPC address (default: Ops:AggregatorGrpcUrl, http://localhost:7001)
        """;

    public async Task<int> RunAsync(string[] args, OpsContext context, CancellationToken ct) {
        ParsedArgs parsed = ParsedArgs.Parse(args, [GrpcOption, FromOption, ToOption, CurrenciesOption], [ExecuteFlag]);
        if (parsed.Positionals.Count > 0)
            throw new UsageException($"fx-refresh takes no arguments, only options: '{parsed.Positionals[0]}'");
        var request = new RefreshFxRatesRequest {
            StartDate = parsed.Get(FromOption) ?? string.Empty,
            EndDate = parsed.Get(ToOption) ?? string.Empty,
            Execute = parsed.Has(ExecuteFlag),
        };
        if (parsed.Get(CurrenciesOption) is string list) {
            List<string> currencies = new();
            foreach (string part in list.Split(',')) {
                string currency = part.Trim().ToUpperInvariant();
                if (currency.Length == 0)
                    throw new UsageException($"--currencies needs comma-separated codes, not '{list}'");
                currencies.Add(currency);
            }
            request.Currencies.AddRange(currencies);
        }

        Uri address = context.GetAggregatorGrpcUrl(parsed.Get(GrpcOption));
        ILogger logger = context.CreateLogger<FxRefreshCommand>();
        RefreshFxRatesReply reply;
        try {
            if (request.Execute)
                logger.LogWarning("Fetching and storing FX rates through {Address}", address);
            reply = await _clientFactory(address).RefreshFxRatesAsync(request, cancellationToken: ct);
        } catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded) {
            logger.LogError("Cannot reach tsx-aggregator at {Address}: {Detail}. Is it running?", address, ex.Status.Detail);
            return ExitCodes.Error;
        }

        if (reply.Currencies.Count == 0) {
            await context.Output.WriteLineAsync($"Error: {reply.ErrorMessage}");
            return ExitCodes.Error;
        }

        await context.Output.WriteLineAsync(reply.Executed
            ? $"FX rates {reply.StartDate}..{reply.EndDate}: {reply.RowsFetched} fetched, {reply.RowsStored} new rows stored."
            : $"Dry run, FX rates {reply.StartDate}..{reply.EndDate}: {reply.RowsFetched} fetched, nothing stored. Re-run with --execute to store them.");
        await context.Output.WriteLineAsync("Currency  Source           Fetched  Stored  Failure");
        foreach (FxCurrencyRefreshResult c in reply.Currencies) {
            string source = c.Source.Length == 0 ? "none" : c.Source;
            await context.Output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"{c.Currency,-9} {source,-16} {c.RowsFetched,7}  {c.RowsStored,6}  {c.Failure}").TrimEnd());
        }
        if (!reply.Success) {
            await context.Output.WriteLineAsync($"Error: {reply.ErrorMessage}");
            return ExitCodes.Error;
        }
        return ExitCodes.Ok;
    }
}
