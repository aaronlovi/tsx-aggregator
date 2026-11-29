using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using InnoAndLogic.Scoring.Data.Fx;
using InnoAndLogic.Scoring.Rules.Common;
using Xunit;

namespace tsx_aggregator.tests;

/// <summary>
/// The shared core's fetchers on responses captured from the real sources on 2026-11-29 (Shared Scoring LLD 14.1,
/// T3b): the Bank of Canada's Valet for USD and GBP, and Frankfurter's ECB rates for both, 2026-11-02 to 2026-11-13.
/// </summary>
public class FxSampleFetcherTests {
    private static readonly DateOnly Start = new(2026, 11, 2);
    private static readonly DateOnly End = new(2026, 11, 13);
    private const string BocUsdUrl = "https://www.bankofcanada.ca/valet/observations/FXUSDCAD/json?start_date=2026-11-02&end_date=2026-11-13";
    private const string BocGbpUrl = "https://www.bankofcanada.ca/valet/observations/FXGBPCAD/json?start_date=2026-11-02&end_date=2026-11-13";
    private const string BocUsdFile = "boc-USD-2026-11-02_2026-11-13.json";
    private const string BocGbpFile = "boc-GBP-2026-11-02_2026-11-13.json";
    private const string FrankfurterFile = "frankfurter-GBP-USD-2026-11-02_2026-11-13.json";

    /// <summary>Answers each known URL with its captured sample file, anything else with 404.</summary>
    private sealed class SampleHandler(Dictionary<string, string> filesByUrl) : HttpMessageHandler {
        public List<string> Requested { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            string url = request.RequestUri!.ToString();
            Requested.Add(url);
            return Task.FromResult(filesByUrl.TryGetValue(url, out string? file)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sample(file), Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static string Sample(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FxSamples", file));

    private static List<FxRateRow> RowsFor(IReadOnlyList<FxRateRow> rows, string baseCurrency, string quoteCurrency) {
        List<FxRateRow> matching = new();
        foreach (FxRateRow row in rows) {
            if (row.BaseCurrency == baseCurrency && row.QuoteCurrency == quoteCurrency)
                matching.Add(row);
        }
        return matching;
    }

    [Fact]
    public async Task BankOfCanadaFetch_WhenGivenTheCapturedResponses_ReadsEveryPublishedDay() {
        var handler = new SampleHandler(new() { [BocUsdUrl] = BocUsdFile, [BocGbpUrl] = BocGbpFile });
        var fetcher = new BankOfCanadaFetcher(new HttpClient(handler));

        Result<IReadOnlyList<FxRateRow>> result = await fetcher.Fetch(new[] { "USD", "GBP" }, Start, End, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(2, handler.Requested.Count);
        List<FxRateRow> usd = RowsFor(result.Value!, "USD", "CAD");
        Assert.Equal(9, usd.Count); // ten business days less Remembrance Day, when the Bank of Canada publishes nothing
        Assert.DoesNotContain(usd, r => r.RateDate == new DateOnly(2026, 11, 11));
        Assert.Equal(new FxRateRow(new DateOnly(2026, 11, 2), "USD", "CAD", 1.3978m, FxSources.BankOfCanada), usd[0]);
        Assert.Equal(new FxRateRow(new DateOnly(2026, 11, 13), "USD", "CAD", 1.4257m, FxSources.BankOfCanada), usd[^1]);
        List<FxRateRow> gbp = RowsFor(result.Value!, "GBP", "CAD");
        Assert.Equal(9, gbp.Count);
        Assert.All(gbp, r => Assert.True(r.Rate > 1.5m));
    }

    [Fact]
    public async Task FrankfurterFetch_WhenGivenTheCapturedResponse_ReadsCadBasedRates() {
        var handler = new SampleHandler(new() {
            ["https://api.frankfurter.dev/v2/rates?from=2026-11-02&to=2026-11-13&base=cad&quotes=GBP,USD&providers=ecb"] = FrankfurterFile,
        });
        var fetcher = new FrankfurterFetcher(new HttpClient(handler));

        Result<IReadOnlyList<FxRateRow>> result = await fetcher.Fetch(new[] { "GBP", "USD" }, Start, End, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(20, result.Value!.Count); // the ECB published on all ten business days, Remembrance Day included
        Assert.All(result.Value!, r => Assert.True(r.BaseCurrency == "CAD" && r.Source == FxSources.Frankfurter));
        Assert.Contains(new FxRateRow(new DateOnly(2026, 11, 2), "CAD", "USD", 0.71563m, FxSources.Frankfurter), result.Value!);
        Assert.Contains(new FxRateRow(new DateOnly(2026, 11, 2), "CAD", "GBP", 0.53327m, FxSources.Frankfurter), result.Value!);
    }

    [Fact]
    public async Task Fetch_WhenBothSourcesGiveUsdForTheSameDay_TheRatesAreInversesWithinOnePercent() {
        // A direction or scale mistake in either parser would put the product far from 1.
        Result<IReadOnlyList<FxRateRow>> boc = await new BankOfCanadaFetcher(new HttpClient(new SampleHandler(new() { [BocUsdUrl] = BocUsdFile })))
            .Fetch(new[] { "USD" }, Start, End, CancellationToken.None);
        Result<IReadOnlyList<FxRateRow>> ecb = await new FrankfurterFetcher(new HttpClient(new SampleHandler(new() {
            ["https://api.frankfurter.dev/v2/rates?from=2026-11-02&to=2026-11-13&base=cad&quotes=USD&providers=ecb"] = FrankfurterFile,
        }))).Fetch(new[] { "USD" }, Start, End, CancellationToken.None);

        Assert.Equal(9, boc.Value!.Count);
        foreach (FxRateRow bocRow in boc.Value!) {
            FxRateRow ecbRow = Assert.Single(ecb.Value!, r => r.RateDate == bocRow.RateDate);
            decimal product = bocRow.Rate * ecbRow.Rate;
            Assert.True(product > 0.99m && product < 1.01m, $"USD on {bocRow.RateDate}: {product}");
        }
    }
}
