using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Data.Fx;
using InnoAndLogic.Scoring.Rules.Common;
using Microsoft.Extensions.Logging;
using Utilities = tsx_aggregator.shared.Utilities;

namespace tsx_aggregator.FxRates;

/// <summary>How an FX refresh is logged, by the FX service and by AdminService's RefreshFxRates alike.</summary>
internal static class FxRefreshLog {
    /// <summary>
    /// One line for the whole refresh, a warning per currency that needed the fallback, and an error when a currency got
    /// no rates or wasn't stored (so it shows in the deploy menu's error list).
    /// </summary>
    internal static void Report(ILogger logger, DateOnly start, DateOnly end, Result<FxRefreshReport> result) {
        string from = Utilities.ToIsoDate(start);
        string to = Utilities.ToIsoDate(end);
        FxRefreshReport? report = result.Value;
        if (report is null) {
            logger.LogError("FX refresh {From}..{To} failed: {Error}", from, to, result.ErrorMessage);
            return;
        }
        List<string> perCurrency = new(report.Currencies.Count);
        foreach (FxCurrencyRefresh currency in report.Currencies)
            perCurrency.Add($"{currency.Currency} {currency.Source ?? "none"} {currency.RowsFetched}/{currency.RowsStored}");
        logger.LogInformation("FX refresh {From}..{To}: {Fetched} rates fetched, {Stored} new ({PerCurrency})",
            from, to, report.RowsFetched, report.RowsStored, string.Join(", ", perCurrency));
        foreach (FxCurrencyRefresh currency in report.Currencies) {
            if (currency.Source == FxSources.Frankfurter)
                logger.LogWarning("FX refresh - {Currency} came from Frankfurter: the Bank of Canada failed", currency.Currency);
        }
        if (result.IsFailure)
            logger.LogError("FX refresh {From}..{To}: {Error}", from, to, result.ErrorMessage);
    }
}
