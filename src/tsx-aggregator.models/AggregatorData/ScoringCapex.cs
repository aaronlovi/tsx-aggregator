using System;
using System.Collections.Generic;

namespace tsx_aggregator.models;

/// <summary>One year's capex for the shared core (Shared Scoring LLD 4.2, W-4).</summary>
/// <param name="Purchases">Capital spending, positive = spent; null = no capex figure (the core's unknown-capex rule).</param>
/// <param name="IsNetOfSales">True when <paramref name="Purchases"/> is already net of PP&amp;E sales, so the core doesn't net them again.</param>
/// <param name="PpeSales">PP&amp;E sales as reported, ≥ 0 (a negative sale is folded into purchases), for the core's median.</param>
internal sealed record CapexInput(decimal? Purchases, bool IsNetOfSales, decimal PpeSales);

/// <summary>A year's capex from its own statement, before V11.</summary>
/// <param name="Input">The capex for the core.</param>
/// <param name="Net">The tsx-style net PP&amp;E figure, negative = outflow, for V11's second pass; null = no capex figure.</param>
internal sealed record StatementCapex(CapexInput Input, decimal? Net);

/// <summary>
/// tsx's capex sources mapped onto the shared core's inputs (Shared Scoring LLD 14.1, T4b), with the semantics measured
/// in M-18: PurchaseOfPPE (a negative sale folded in) as purchases, without tsx's floor at the net PP&amp;E outflow
/// (O-5); otherwise a net outflow, CapitalExpenditureReported or a negative CapitalExpenditure, already net of sales;
/// then V11, capex filed as investment purchases. The median cap on sales and capex ≥ 0 are the core's (W-4).
/// </summary>
internal static class ScoringCapex {
    /// <summary>
    /// The capex of each year in <paramref name="years"/>, by year end. <paramref name="statements"/> are every kept
    /// annual cash-flow statement: the sign fault is judged over all of them.
    /// </summary>
    internal static Dictionary<DateOnly, CapexInput> ForYears(
        IReadOnlyDictionary<DateOnly, RawReportDataMap> statements, IReadOnlyDictionary<DateOnly, CashFlowItem> years) {
        bool purchasesHaveTheWrongSign = FilesPurchasesAsPositive(statements);

        // The tsx-style net PP&E figure (negative = outflow) beside each capex, for V11's second pass.
        Dictionary<DateOnly, CapexInput> capex = new(years.Count);
        Dictionary<DateOnly, decimal> netFigures = new(years.Count);
        foreach (DateOnly yearEnd in years.Keys) {
            StatementCapex fromStatement = FromStatement(statements[yearEnd], purchasesHaveTheWrongSign);
            capex[yearEnd] = fromStatement.Input;
            if (fromStatement.Net is decimal netFigure)
                netFigures[yearEnd] = netFigure;
        }

        ApplyCapexFiledAsInvestments(statements, years, capex, netFigures);
        return capex;
    }

    /// <summary>
    /// TMX's sign fault (PLZ.UN 2022-25, TF 2022): a company that never reports a negative PurchaseOfPPE files its
    /// purchases as positive. Narrowed (Aaron, 2026-11-28): only that consistent convention, and not in a year with a
    /// net PP&amp;E outflow, where a positive figure may be a real net sale.
    /// </summary>
    private static bool FilesPurchasesAsPositive(IReadOnlyDictionary<DateOnly, RawReportDataMap> statements) {
        foreach (RawReportDataMap statement in statements.Values) {
            if (statement["PurchaseOfPPE"] is decimal purchase && purchase < 0)
                return false;
        }
        return true;
    }

    /// <summary>The year's capex from its own statement, and the tsx-style net figure; the net is null with no capex.</summary>
    private static StatementCapex FromStatement(RawReportDataMap statement, bool purchasesHaveTheWrongSign) {
        decimal sale = statement["SaleOfPPE"] ?? 0m;
        decimal ppeSales = Math.Max(sale, 0m);
        decimal? netPpe = statement["NetPPEPurchaseAndSale"];

        if (statement["PurchaseOfPPE"] is decimal reportedPurchase) {
            decimal purchase = purchasesHaveTheWrongSign && reportedPurchase > 0m && !(netPpe is decimal n && n < 0m)
                ? -reportedPurchase
                : reportedPurchase;
            decimal spent = -(purchase + Math.Min(sale, 0m));
            // A positive purchase left as it is (not the sign fault) is no spending: capex 0, as W-4's floor gives.
            return new StatementCapex(new CapexInput(Math.Max(spent, 0m), IsNetOfSales: false, ppeSales), purchase + sale);
        }
        if (netPpe is decimal net) {
            if (net >= 0m && statement["CapitalExpenditureReported"] is decimal reportedCapex)
                return NetOfSales(reportedCapex, ppeSales);
            if (net < 0m)
                return NetOfSales(-net, ppeSales);
            return new StatementCapex(new CapexInput(null, IsNetOfSales: false, ppeSales), null); // a net sale alone is not trusted (decision 21)
        }
        if (statement["CapitalExpenditureReported"] is decimal capitalExpenditureReported)
            return NetOfSales(capitalExpenditureReported, ppeSales);
        if (statement["CapitalExpenditure"] is decimal capitalExpenditure && capitalExpenditure < 0m)
            return NetOfSales(-capitalExpenditure, ppeSales);
        return new StatementCapex(new CapexInput(null, IsNetOfSales: false, ppeSales), null);

        static StatementCapex NetOfSales(decimal spent, decimal sales) => new(new CapexInput(spent, IsNetOfSales: true, sales), -spent);
    }

    /// <summary>
    /// V11: a year with D&amp;A but no capex takes the investment purchases that look like its capex; when any year did,
    /// a year of the same company with capex under a quarter of its D&amp;A adds them too. Both are net figures.
    /// </summary>
    private static void ApplyCapexFiledAsInvestments(IReadOnlyDictionary<DateOnly, RawReportDataMap> statements,
        IReadOnlyDictionary<DateOnly, CashFlowItem> years, Dictionary<DateOnly, CapexInput> capex, Dictionary<DateOnly, decimal> netFigures) {
        bool companyFilesCapexAsInvestments = false;
        foreach ((DateOnly yearEnd, CashFlowItem item) in years) {
            if (capex[yearEnd].Purchases is null
                && CompanyReport.CapExFiledAsInvestments(statements[yearEnd], item) is decimal investments) {
                capex[yearEnd] = capex[yearEnd] with { Purchases = -investments, IsNetOfSales = true };
                netFigures[yearEnd] = investments;
                companyFilesCapexAsInvestments = true;
            }
        }
        if (!companyFilesCapexAsInvestments)
            return;

        foreach ((DateOnly yearEnd, CashFlowItem item) in years) {
            if (!netFigures.TryGetValue(yearEnd, out decimal net))
                continue;
            if (-net < 0.25m * (item.DepreciationAndAmortization + item.Depletion)
                && CompanyReport.CapExFiledAsInvestments(statements[yearEnd], item) is decimal investments) {
                netFigures[yearEnd] = net + investments;
                capex[yearEnd] = capex[yearEnd] with { Purchases = -(net + investments), IsNetOfSales = true };
            }
        }
    }
}
