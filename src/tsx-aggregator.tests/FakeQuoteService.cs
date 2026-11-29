using System.Collections.Generic;
using System.Threading.Tasks;
using Moq;
using tsx_aggregator.Services;

namespace tsx_aggregator.tests;

/// <summary>A quote service for tests that build the request processor, which fills each company's price.</summary>
internal static class FakeQuoteService {
    /// <summary>A ready quote service that prices every requested symbol at <paramref name="price"/>.</summary>
    public static IQuoteService PricingEverySymbol(decimal price) {
        var ready = new TaskCompletionSource();
        ready.SetResult();
        var quotes = new Mock<IQuoteService>();
        _ = quotes.Setup(q => q.QuoteServiceReady).Returns(ready);
        _ = quotes.Setup(q => q.PostRequest(It.IsAny<QuoteServiceInputBase>()))
            .Callback<QuoteServiceInputBase>(req => {
                var prices = new Dictionary<string, decimal>();
                foreach (string symbol in ((QuoteServiceFillPricesForSymbolsInput)req).Symbols)
                    prices[symbol] = price;
                _ = req.Completed.TrySetResult(prices);
            })
            .Returns(true);
        return quotes.Object;
    }
}
