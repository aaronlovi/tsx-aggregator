namespace tsx_aggregator.models;

internal class CashFlowItem
{
    internal CashFlowItem() { }

    internal decimal? NetIncomeFromContinuingOperations { get; set; }
    /// <summary>Operating cash flow as reported (the total, else continuing operations); null when the statement has none.</summary>
    internal decimal? ReportedOperatingCashFlow { get; set; }
    internal decimal GrossCashFlow { get; set; }
    /// <summary>True when the statement had a change in cash, or opening and closing cash.</summary>
    internal bool HasCashChange { get; set; }
    /// <summary>CashDividendsPaid, positive as reported; 0 when the key is missing.</summary>
    internal decimal DividendsPaid { get; set; }
    internal decimal NetIssuanceOfDebt { get; set; }
    internal decimal NetIssuanceOfStock { get; set; }
    internal decimal NetIssuanceOfPreferredStock { get; set; }
    internal decimal ChangeInWorkingCapital { get; set; }
    /// <summary>Depreciation plus amortization, counted once (see CompanyReport.SetDepreciationAndAmortization).</summary>
    internal decimal DepreciationAndAmortization { get; set; }
    internal decimal Depletion { get; set; }
    internal decimal DeferredTax { get; set; }
    internal decimal OtherNonCashItems { get; set; }
    /// <summary>Net purchases and sales of PP&amp;E, as reported: negative for a net outflow.</summary>
    internal decimal NetPPEPurchaseAndSale { get; set; }
    /// <summary>PP&amp;E purchases alone, negative (a negative sale counts as one); null without a purchases key.</summary>
    internal decimal? PPEPurchases { get; set; }
    /// <summary>PP&amp;E sales, 0 or more.</summary>
    internal decimal PPESales { get; set; }
    /// <summary>True when the statement had any capex key. Missing capex is unknown, not zero.</summary>
    internal bool HasCapExData { get; set; }

    // Derived properties

    /// <summary>False for a nearly empty statement, with neither operating cash flow nor net income (V8).</summary>
    internal bool HasOperatingFigures => ReportedOperatingCashFlow is not null || NetIncomeFromContinuingOperations is not null;

    /// <summary>
    /// False for a nearly empty statement, which would count as a year of 0 (V9). Operating figures without a cash change
    /// do count: the provider leaves a zero change out for companies that hold no cash.
    /// </summary>
    internal bool IsUsableForNetCashFlow => HasCashChange || HasOperatingFigures;

    internal decimal NetCashFlow => GrossCashFlow - (NetIssuanceOfDebt + NetIssuanceOfStock + NetIssuanceOfPreferredStock);
    /// <summary>
    /// Net capital expenditure, with sales counted up to the company's median year (V7): positive when the company
    /// spent more on PP&amp;E than that.
    /// </summary>
    internal decimal CapEx => -NetPPEPurchaseAndSale;
    /// <summary>
    /// A year with depreciation, amortization or depletion but no capex data would add the non-cash charges back
    /// without subtracting the spending they stand for, so it is left out of the owner-earnings average. So is a year
    /// with neither operating cash flow nor net income, which would count as minus its capex (V8).
    /// </summary>
    internal bool IsUsableForOwnerEarnings => HasOperatingFigures
        && (HasCapExData || DepreciationAndAmortization + Depletion <= 0);
    /// <summary>
    /// Reported operating cash flow minus capex (V1). Only a statement without operating cash flow is rebuilt from
    /// net income and the non-cash items, because the rebuild misses every line outside the keys it reads, such as
    /// operating gains and losses, impairments, and (where DeferredTax is the whole tax expense) taxes paid.
    /// </summary>
    internal decimal OwnerEarnings => ReportedOperatingCashFlow is decimal operatingCashFlow
        ? operatingCashFlow - CapEx
        : RebuiltOwnerEarnings;

    private decimal RebuiltOwnerEarnings => (NetIncomeFromContinuingOperations ?? 0)
        + DepreciationAndAmortization
        + Depletion
        + DeferredTax
        + OtherNonCashItems
        - CapEx
        + ChangeInWorkingCapital;
}
