using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using tsx_aggregator.shared;
using static tsx_aggregator.shared.Constants;

namespace tsx_aggregator.models;

public class CompanyReport
{
    private readonly SortedDictionary<DateOnly, RawReportDataMap> _annualRawCashFlowReports;
    private readonly SortedDictionary<DateOnly, RawReportDataMap> _annualRawIncomeStatements;
    private readonly SortedDictionary<DateOnly, RawReportDataMap> _annualRawBalanceSheets;

    private readonly SortedDictionary<DateOnly, RawReportDataMap> _nonAnnualRawCashFlowReports;
    private readonly SortedDictionary<DateOnly, RawReportDataMap> _nonAnnualRawIncomeStatements;
    private readonly SortedDictionary<DateOnly, RawReportDataMap> _nonAnnualRawBalanceSheets;

    private readonly SortedDictionary<DateOnly, CashFlowItem> _annualProcessedCashFlowItems;
    private readonly Dictionary<DateOnly, EconomicEarningsGuard> _economicEarningsGuards = new();

    /// <summary>TMX's accumulated other comprehensive income (Q-16; M-12, M-18).</summary>
    internal const string AociKey = "GainsLossesNotAffectingRetainedEarnings";

    // An opening annual balance sheet counts for ROE only if it is about a year before the closing one (decision 24).
    // The minimum also says whether an annual cash-flow statement counts as a year (V12).
    private const int MinDaysBetweenAnnualBalanceSheets = 330;
    private const int MaxDaysBetweenAnnualBalanceSheets = 400;

    // Long-term debt, preferring the figure that includes capital leases. One list, so the current figure (check 1)
    // and the balance sheet debt change (the B3 fallback for net debt issuance) can't drift apart.
    internal static readonly string[] LongTermDebtKeys = ["LongTermDebtAndCapitalLeaseObligation", "LongTermDebt"];

    // Debt due within a year, in the same order as LongTermDebtKeys, so leases are counted on both sides or on neither
    // (X3). Also the current debt taken out of working capital.
    internal static readonly string[] ShortTermDebtKeys = ["CurrentDebtAndCapitalLeaseObligation", "CurrentDebt"];

    // The newest annual cash-flow statement is the latest year only if the company's newest report is at most this much
    // newer: a year, and the time an annual report takes. Beyond that an annual statement is missing (V2).
    private const int MaxDaysFromLatestYearToNewestReport = 460;

    // Dates of the report sets the current and oldest balance sheet figures come from.
    private DateOnly? _mostRecentReportDate;
    private DateOnly? _oldestReportDate;

    public CompanyReport(string symbol, string name, string exchange, long curNumShares)
    {
        Symbol = symbol;
        Name = name;
        Exchange = exchange;
        CurNumShares = curNumShares;
        _annualRawCashFlowReports = [];
        _annualRawIncomeStatements = [];
        _annualRawBalanceSheets = [];
        _nonAnnualRawCashFlowReports = [];
        _nonAnnualRawIncomeStatements = [];
        _nonAnnualRawBalanceSheets = [];
        _annualProcessedCashFlowItems = [];
    }

    #region PUBLIC PROPERTIES

    public long CurNumShares { get; init; }

    /// <summary>
    /// The currency of the most recent balance sheet (e.g. "CAD", "USD"); null if not known (raw reports stored before
    /// review X1). The web API's figures are converted from it into the listing currency (X1,
    /// <see cref="ProcessedReportFields.InListingCurrency"/>).
    /// </summary>
    public string? ReportingCurrency { get; private set; }
    public string Symbol { get; init; }
    public string Name { get; init; }
    public string Exchange { get; init; }
    // Null means the source data didn't have the figure (W1). Goodwill, intangibles and long-term debt stay 0 when
    // missing (decisions 6 and 7).
    public decimal? CurTotalShareholdersEquity { get; set; }
    public decimal CurGoodwill { get; set; }
    public decimal CurIntangibles { get; set; }
    public decimal CurLongTermDebt { get; set; }
    /// <summary>Debt due within a year, leases included when the long-term figure includes them (X3); 0 when the sheets have none.</summary>
    public decimal CurShortTermDebt { get; set; }
    /// <summary>From the most recent annual cash flow; null when there is none, 0 when it has no dividends key.</summary>
    public decimal? CurDividendsPaid { get; set; }
    public decimal? CurRetainedEarnings { get; set; }
    /// <summary>
    /// True when CurRetainedEarnings isn't from the most recent balance sheet (which lacks it) but estimated from the
    /// nearest earlier one with net income - dividends (decision 23).
    /// </summary>
    public bool CurRetainedEarningsEstimated { get; private set; }
    /// <summary>Null when the current retained earnings are missing.</summary>
    public decimal? CurAdjustedRetainedEarnings { get; set; }
    public decimal? OldestRetainedEarnings { get; set; }
    /// <summary>True when OldestRetainedEarnings is estimated back from the next balance sheet that has it (decision 23).</summary>
    public bool OldestRetainedEarningsEstimated { get; private set; }
    /// <summary>Equity less goodwill and intangibles; null when equity is missing.</summary>
    public decimal? CurBookValue => CurTotalShareholdersEquity - (CurGoodwill + CurIntangibles);
    /// <summary>Nearly empty statements are left out (V9). Null when no annual cash flow statement is left.</summary>
    public decimal? AverageNetCashFlow => AverageOverNetCashFlowYears(item => item.NetCashFlow);
    /// <summary>
    /// Dividends averaged over the same annual statements as <see cref="AverageNetCashFlow"/>, which is after dividends:
    /// the add-back for the est. return from cash flow (R94). Null when no annual cash flow statement is left.
    /// </summary>
    public decimal? AverageDividendsPaid => AverageOverNetCashFlowYears(item => item.DividendsPaid);
    /// <summary>
    /// Years without capex data are left out (decision 15). Null when no year is left, or there are no annual
    /// cash flow statements.
    /// </summary>
    public decimal? AverageOwnerEarnings
    {
        get
        {
            List<CashFlowItem> usableItems = [.. _annualProcessedCashFlowItems.Values.Where(item => item.IsUsableForOwnerEarnings)];
            return usableItems.Count == 0 ? null : usableItems.Sum(item => item.OwnerEarnings) / usableItems.Count;
        }
    }
    /// <summary>
    /// Owner earnings of the newest annual statement; null when they can't stand for the latest year (V2, see
    /// <see cref="CalcLatestYear"/>).
    /// </summary>
    public decimal? LatestOwnerEarnings { get; private set; }
    /// <summary>
    /// Net cash flow of the newest annual statement, for display next to the average (V6); null under the same rules as
    /// <see cref="LatestOwnerEarnings"/>, except that it needs no capex.
    /// </summary>
    public decimal? LatestNetCashFlow { get; private set; }
    public int NumAnnualProcessedCashFlowReports => _annualProcessedCashFlowItems.Count;
    // Return on equity inputs (B11, decisions 8 and 24): a numerator sum and an equity sum per ROE, so the checks can
    // fail a non-positive equity. Null when there is no figure to use.
    /// <summary>Net cash flow + dividends over the ROE years (pre-dividend, like owner earnings).</summary>
    public decimal? RoeCashFlowNumerator { get; private set; }
    /// <summary>Equity the <see cref="RoeCashFlowNumerator"/> years were earned on.</summary>
    public decimal? RoeCashFlowEquity { get; private set; }
    /// <summary>Owner earnings over the ROE years that count for owner earnings (decision 15).</summary>
    public decimal? RoeOwnerEarningsNumerator { get; private set; }
    /// <summary>Equity the <see cref="RoeOwnerEarningsNumerator"/> years were earned on.</summary>
    public decimal? RoeOwnerEarningsEquity { get; private set; }
    /// <summary>
    /// ROE (OE) of each year with closing equity that counts for owner earnings, most recent first: the years
    /// behind check 16 (C16, decision 28).
    /// </summary>
    public IReadOnlyList<AnnualReturnOnEquity> RoeOwnerEarningsByYear { get; private set; } = [];
    /// <summary>
    /// The shared scoring core's figures (Shared Scoring LLD 6.8), stored with the processed report from T6; null when the
    /// core rejected the input, and absent in reports stored before. Until T11 the old fields stay beside them.
    /// </summary>
    public InnoAndLogic.Scoring.Rules.Aggregation.CompanyFigures? ScoringFigures { get; set; }

    /// <summary>
    /// <see cref="ScoringFigures"/> from a stored processed report; null when it has none (stored before T6, or the core
    /// rejected the input), which the request processor shows as rebuilding.
    /// </summary>
    /// <exception cref="JsonException">The report or its figures are not valid JSON of that shape.</exception>
    public static InnoAndLogic.Scoring.Rules.Aggregation.CompanyFigures? ReadScoringFigures(string serializedReport) {
        using var doc = JsonDocument.Parse(serializedReport);
        return doc.RootElement.TryGetProperty(nameof(ScoringFigures), out JsonElement figures)
            ? JsonSerializer.Deserialize<InnoAndLogic.Scoring.Rules.Aggregation.CompanyFigures>(figures)
            : null;
    }
    /// <summary>The inputs of the financial scorecard (V5); null without annual balance sheets.</summary>
    public FinancialInputs? Financial { get; private set; }
    [JsonIgnore] public string ToShortString => $"{Symbol}/{Name}";

    #endregion

    #region PUBLIC API

    public void AddBalanceSheet(ReportPeriodTypes rptPeriodType, DateOnly reportDate, RawReportDataMap rpt) =>
        _ = ByPeriodType(rptPeriodType, _annualRawBalanceSheets, _nonAnnualRawBalanceSheets)?.TryAdd(reportDate, rpt);

    public void AddCashFlowStatement(ReportPeriodTypes rptPeriodType, DateOnly reportDate, RawReportDataMap rpt) =>
        _ = ByPeriodType(rptPeriodType, _annualRawCashFlowReports, _nonAnnualRawCashFlowReports)?.TryAdd(reportDate, rpt);

    public void AddIncomeStatement(ReportPeriodTypes rptPeriodType, DateOnly reportDate, RawReportDataMap rpt) =>
        _ = ByPeriodType(rptPeriodType, _annualRawIncomeStatements, _nonAnnualRawIncomeStatements)?.TryAdd(reportDate, rpt);

    // A second report for a date already added is ignored.
    public void AddAnnualIncomeStatement(DateOnly reportDate, RawReportDataMap rpt) => _ = _annualRawIncomeStatements.TryAdd(reportDate, rpt);
    public void AddAnnualBalanceSheet(DateOnly reportDate, RawReportDataMap rpt) => _ = _annualRawBalanceSheets.TryAdd(reportDate, rpt);
    public void AddAnnualCashFlowStatement(DateOnly reportDate, RawReportDataMap rpt) => _ = _annualRawCashFlowReports.TryAdd(reportDate, rpt);
    public void AddNonAnnualIncomeStatement(DateOnly reportDate, RawReportDataMap rpt) => _ = _nonAnnualRawIncomeStatements.TryAdd(reportDate, rpt);
    public void AddNonAnnualBalanceSheet(DateOnly reportDate, RawReportDataMap rpt) => _ = _nonAnnualRawBalanceSheets.TryAdd(reportDate, rpt);
    public void AddNonAnnualCashFlowStatement(DateOnly reportDate, RawReportDataMap rpt) => _ = _nonAnnualRawCashFlowReports.TryAdd(reportDate, rpt);

    public void ProcessReports(IList<string> warnings)
    {
        RemoveAnnualSetsReplacedAtTheUsualYearEnd();
        RemoveAnnualSheetsWithImplausibleEquity(warnings);
        TransformOldestFinancialReports(warnings);
        TransformMostRecentFinancialReports(warnings);
        TransformRawFinancialReports(warnings);
        TransformMostRecentAnnualDividends();
        CalcReturnOnEquityInputs();
        CalcLatestYear();
        CalcFinancialInputs();
        IsProcessed = true;
    }

    #endregion

    #region SHARED SCORING CORE ADAPTER INPUTS

    /// <summary>True once <see cref="ProcessReports"/> has run: the adapter reads only processed reports.</summary>
    internal bool IsProcessed { get; private set; }

    /// <summary>
    /// The annual cash-flow statements that count as years, oldest first: after V12b and V12, with their figures (the
    /// capex fields after V11 and V7, which the shared core's adapter doesn't use).
    /// </summary>
    internal IReadOnlyDictionary<DateOnly, CashFlowItem> AnnualCashFlowItems => _annualProcessedCashFlowItems;

    /// <summary>
    /// The years whose economic earnings a V5 guard set (W-14): from the share counts (GSY) or none (NA's takeover). Only
    /// years with an opening sheet and both share counts; the shared core takes them as overrides.
    /// </summary>
    internal IReadOnlyDictionary<DateOnly, EconomicEarningsGuard> EconomicEarningsGuards => _economicEarningsGuards;

    /// <summary>The annual income statements as reported, kept after V12b, oldest first.</summary>
    internal IReadOnlyDictionary<DateOnly, RawReportDataMap> AnnualRawIncomeStatements => _annualRawIncomeStatements;

    /// <summary>The annual balance sheets as reported, kept after V12b and the equity guard, oldest first.</summary>
    internal IReadOnlyDictionary<DateOnly, RawReportDataMap> AnnualRawBalanceSheets => _annualRawBalanceSheets;

    /// <summary>The date of the newest complete report set, the current figures' source; null when there is none.</summary>
    internal DateOnly? MostRecentReportDate => _mostRecentReportDate;

    /// <summary>The annual cash-flow statements as reported, kept after V12b (V12's drops included), oldest first.</summary>
    internal IReadOnlyDictionary<DateOnly, RawReportDataMap> AnnualRawCashFlowReports => _annualRawCashFlowReports;

    /// <summary>
    /// The latest period end of any annual or quarterly report kept after V12b (W-5, W-8): every statement type, so a
    /// newer quarter counts even without an annual set. Null when there is no report.
    /// </summary>
    internal DateOnly? NewestKeptReportDate
    {
        get
        {
            DateOnly? newest = null;
            // V12's dropped statements count too: as measured in M-17 (g), and one is always within 330 days of a year.
            SortedDictionary<DateOnly, RawReportDataMap>[] keptReports = [
                _annualRawCashFlowReports, _annualRawIncomeStatements, _annualRawBalanceSheets,
                _nonAnnualRawCashFlowReports, _nonAnnualRawIncomeStatements, _nonAnnualRawBalanceSheets];
            foreach (SortedDictionary<DateOnly, RawReportDataMap> reports in keptReports)
            {
                foreach (DateOnly date in reports.Keys)
                {
                    if (newest is not DateOnly current || date > current)
                        newest = date;
                }
            }
            return newest;
        }
    }

    #endregion

    #region PRIVATE HELPER METHODS

    private decimal? AverageOverNetCashFlowYears(Func<CashFlowItem, decimal> valueOf)
    {
        List<CashFlowItem> usableItems = [.. _annualProcessedCashFlowItems.Values.Where(item => item.IsUsableForNetCashFlow)];
        return usableItems.Count == 0 ? null : usableItems.Sum(valueOf) / usableItems.Count;
    }

    private void TransformOldestFinancialReports(IList<string> warnings)
    {
        // The earliest complete report set; an annual set wins a tie with a non-annual one. Every balance sheet
        // without a matching cash flow or income statement is warned about.
        if (FindReportSet((candidate, pick) => candidate <= pick, warnings) is not (DateOnly oldestReportDate, var oldestBalanceSheet)
            || oldestReportDate == DateOnly.MaxValue) // The old loops' "none found" sentinel, kept as it was
        {
            return;
        }

        _oldestReportDate = oldestReportDate;
        if (oldestBalanceSheet.HasValue("RetainedEarnings"))
            OldestRetainedEarnings = oldestBalanceSheet["RetainedEarnings"]!.Value;
        else
            LogMissingPropertyWarning(oldestReportDate, "RetainedEarnings", warnings);
    }

    /// <summary>
    /// The complete report set (a balance sheet with a cash flow and an income statement of the same date) that
    /// <paramref name="replaces"/> picks: non-annual sets oldest first, then annual sets oldest first, each one
    /// replacing the pick so far when replaces(its date, the pick's date) is true. Null when there is no complete
    /// set. With <paramref name="warnings"/>, every balance sheet missing a matching statement is warned about.
    /// </summary>
    private (DateOnly Date, RawReportDataMap BalanceSheet)? FindReportSet(
        Func<DateOnly, DateOnly, bool> replaces, IList<string>? warnings)
    {
        List<(DateOnly Date, RawReportDataMap BalanceSheet)> nonAnnual = CompleteReportSets(
            _nonAnnualRawBalanceSheets, _nonAnnualRawCashFlowReports, _nonAnnualRawIncomeStatements, "Non-annual", warnings);
        List<(DateOnly Date, RawReportDataMap BalanceSheet)> annual = CompleteReportSets(
            _annualRawBalanceSheets, _annualRawCashFlowReports, _annualRawIncomeStatements, "Annual", warnings);

        (DateOnly Date, RawReportDataMap BalanceSheet)? pick = null;
        foreach ((DateOnly Date, RawReportDataMap BalanceSheet) set in nonAnnual.Concat(annual))
        {
            if (pick is not (DateOnly pickDate, _) || replaces(set.Date, pickDate))
                pick = set;
        }
        return pick;
    }

    /// <summary>The latest complete annual report set dated on or before <paramref name="notAfter"/>; null when there is none.</summary>
    private (DateOnly Date, RawReportDataMap BalanceSheet)? LatestCompleteAnnualSet(DateOnly notAfter)
    {
        (DateOnly Date, RawReportDataMap BalanceSheet)? latest = null;
        foreach ((DateOnly Date, RawReportDataMap BalanceSheet) set in CompleteReportSets(
            _annualRawBalanceSheets, _annualRawCashFlowReports, _annualRawIncomeStatements, "Annual", warnings: null))
        {
            if (set.Date <= notAfter)
                latest = set;
        }
        return latest;
    }

    /// <summary>The balance sheets, oldest first, that have a cash flow and an income statement of the same date.</summary>
    private static List<(DateOnly Date, RawReportDataMap BalanceSheet)> CompleteReportSets(
        SortedDictionary<DateOnly, RawReportDataMap> balanceSheets,
        SortedDictionary<DateOnly, RawReportDataMap> cashFlowStatements,
        SortedDictionary<DateOnly, RawReportDataMap> incomeStatements,
        string periodLabel,
        IList<string>? warnings)
    {
        List<(DateOnly Date, RawReportDataMap BalanceSheet)> sets = [];
        foreach ((DateOnly reportDate, RawReportDataMap balanceSheet) in balanceSheets)
        {
            bool foundMatchingCashFlow = cashFlowStatements.ContainsKey(reportDate);
            bool foundMatchingIncome = incomeStatements.ContainsKey(reportDate);
            if (!foundMatchingCashFlow)
                warnings?.Add($"{periodLabel} balance sheet for {reportDate} but no matching cash flow statement");
            if (!foundMatchingIncome)
                warnings?.Add($"{periodLabel} balance sheet for {reportDate} but no matching income statement");
            if (foundMatchingCashFlow && foundMatchingIncome)
                sets.Add((reportDate, balanceSheet));
        }
        return sets;
    }

    /// <summary>The annual or non-annual collection for a period type; null for an undefined period type.</summary>
    private static SortedDictionary<DateOnly, RawReportDataMap>? ByPeriodType(
        ReportPeriodTypes rptPeriodType,
        SortedDictionary<DateOnly, RawReportDataMap> annual,
        SortedDictionary<DateOnly, RawReportDataMap> nonAnnual) =>
        rptPeriodType switch
        {
            ReportPeriodTypes.Annual => annual,
            ReportPeriodTypes.Quarterly or ReportPeriodTypes.SemiAnnual => nonAnnual, // Semi-annual is treated as quarterly
            _ => null,
        };

    /// <summary>
    /// Current dividends come from the most recent annual cash flow statement that counts (V12), so they cover a full year like the
    /// annual averages they are combined with. Quarterly dividend figures are unreliable (decision 18). 0 when that
    /// statement has no CashDividendsPaid.
    /// </summary>
    private void TransformMostRecentAnnualDividends()
    {
        if (_annualProcessedCashFlowItems.Count == 0)
            return;

        CurDividendsPaid = _annualProcessedCashFlowItems.Values.Last().DividendsPaid;
    }

    private void TransformMostRecentFinancialReports(IList<string> warnings)
    {
        // The latest complete report set; an annual set wins a tie with a non-annual one.
        if (FindReportSet((candidate, pick) => candidate >= pick, warnings: null) is not (DateOnly mostRecentReportDate, var mostRecentBalanceSheet)
            || mostRecentReportDate == DateOnly.MinValue) // The old loops' "none found" sentinel, kept as it was
        {
            return;
        }

        _mostRecentReportDate = mostRecentReportDate;
        ReportingCurrency = mostRecentBalanceSheet.Currency;

        if (mostRecentBalanceSheet.HasValue("StockholdersEquity"))
            CurTotalShareholdersEquity = mostRecentBalanceSheet["StockholdersEquity"]!.Value;
        else
            warnings.Add("TransformMostRecentFinancialReports: missing property current StockholdersEquity");

        // A missing figure leaves the property at 0 (decisions 6 and 7).
        if (GoodwillOf(mostRecentBalanceSheet) is decimal goodwill)
            CurGoodwill = goodwill;
        else
            warnings.Add("TransformMostRecentFinancialReports: missing property current Goodwill");

        if (IntangiblesOf(mostRecentBalanceSheet) is decimal intangibles)
            CurIntangibles = intangibles;
        else
            warnings.Add("Most recent figures: missing property current Intangibles");

        // Debt missing from the latest sheet, usually an interim one, comes from the latest complete annual sheet
        // (code review X4, decision 4): a sparse quarter must not make a company look debt-free. Goodwill and
        // intangibles are not filled, because a key missing there is as often a reclassification as a gap.
        (DateOnly Date, RawReportDataMap BalanceSheet)? latestAnnual = LatestCompleteAnnualSet(mostRecentReportDate);

        if (mostRecentBalanceSheet.FirstPresent(LongTermDebtKeys) is decimal longTermDebt)
            CurLongTermDebt = longTermDebt;
        else if (latestAnnual is (DateOnly annualDate, var annualBalanceSheet) && annualBalanceSheet.FirstPresent(LongTermDebtKeys) is decimal annualLongTermDebt)
        {
            CurLongTermDebt = annualLongTermDebt;
            warnings.Add($"Most recent figures: current LongTermDebt from the annual balance sheet of {annualDate}");
        }
        else
            warnings.Add("Most recent figures: missing property current LongTermDebt");

        // No key means no debt due within a year, which is common, so that is not warned about (X3, decision 5).
        if (mostRecentBalanceSheet.FirstPresent(ShortTermDebtKeys) is decimal shortTermDebt)
            CurShortTermDebt = shortTermDebt;
        else if (latestAnnual is (DateOnly annualDate, var annualBalanceSheet) && annualBalanceSheet.FirstPresent(ShortTermDebtKeys) is decimal annualShortTermDebt)
        {
            CurShortTermDebt = annualShortTermDebt;
            warnings.Add($"Most recent figures: current ShortTermDebt from the annual balance sheet of {annualDate}");
        }

        if (mostRecentBalanceSheet.HasValue("RetainedEarnings"))
            CurRetainedEarnings = mostRecentBalanceSheet["RetainedEarnings"]!.Value;
        else
            warnings.Add("Most recent figures: missing property current RetainedEarnings");
    }

    /// <summary>
    /// Goodwill, else the combined figure less other intangibles, else all of the combined figure; null when none. A
    /// lifted subtraction is null when either side is missing.
    /// </summary>
    internal static decimal? GoodwillOf(RawReportDataMap balanceSheet)
    {
        decimal? combined = balanceSheet["GoodwillAndOtherIntangibleAssets"];
        return balanceSheet["Goodwill"] ?? (combined - balanceSheet["OtherIntangibleAssets"]) ?? combined;
    }

    /// <summary>Other intangibles, else the combined figure less goodwill (no "all of the combined figure" fallback); null when none.</summary>
    internal static decimal? IntangiblesOf(RawReportDataMap balanceSheet) =>
        balanceSheet["OtherIntangibleAssets"] ?? (balanceSheet["GoodwillAndOtherIntangibleAssets"] - balanceSheet["Goodwill"]);

    /// <summary>
    /// An annual balance sheet whose equity is over 100 times both neighbouring annual sheets' (absolute values) is a
    /// unit fault and is left out, before anything reads the sheets (M-18; XTRA's 2022-07-31 sheet, ×10⁶). Only a
    /// spike: a jump that lasts (a shell becoming a real company, GO.U, HMMC, EDCU) has no larger neighbour after it,
    /// and the oldest and newest sheets are never dropped.
    /// </summary>
    private void RemoveAnnualSheetsWithImplausibleEquity(IList<string> warnings)
    {
        List<SheetEquity> equities = new();
        foreach ((DateOnly date, RawReportDataMap sheet) in _annualRawBalanceSheets)
        {
            if (sheet["StockholdersEquity"] is decimal equity)
                equities.Add(new SheetEquity(date, Math.Abs(equity)));
        }

        List<DateOnly> spikes = new();
        for (int i = 1; i < equities.Count - 1; i++)
        {
            decimal largerNeighbour = Math.Max(equities[i - 1].Equity, equities[i + 1].Equity);
            if (largerNeighbour > 0 && equities[i].Equity > 100M * largerNeighbour)
                spikes.Add(equities[i].Date);
        }
        foreach (DateOnly date in spikes)
        {
            _ = _annualRawBalanceSheets.Remove(date);
            warnings.Add($"Annual balance sheet for {date} left out: its equity is over 100 times both neighbouring sheets'");
        }
    }

    private void TransformRawFinancialReports(IList<string> warnings)
    {
        foreach ((DateOnly reportDate, RawReportDataMap rawCashFlowReport) in _annualRawCashFlowReports)
        {
            if (_annualProcessedCashFlowItems.ContainsKey(reportDate))
                continue;

            var cashFlowReport = new CashFlowItem();

            // Each fallback (`??`) is evaluated, and warns, only when the figures before it are missing.
            if ((rawCashFlowReport["NetIncomeFromContinuingOperations"]
                    ?? CalcIncomeStatement_NetIncomeFromContinuingOperations(reportDate, warnings)) is decimal netIncome)
                cashFlowReport.NetIncomeFromContinuingOperations = netIncome;
            else
                LogMissingPropertyWarning(reportDate, "NetIncomeFromContinuingOperations", warnings);

            // The total first: capex covers the whole company, discontinued operations included (V1b)
            cashFlowReport.ReportedOperatingCashFlow =
                rawCashFlowReport.FirstPresent("OperatingCashFlow", "CashFlowFromContinuingOperatingActivities");

            if ((rawCashFlowReport["ChangesInCash"]
                    ?? (rawCashFlowReport["EndCashPosition"] - rawCashFlowReport["BeginningCashPosition"])) is decimal grossCashFlow)
            {
                cashFlowReport.GrossCashFlow = grossCashFlow;
                cashFlowReport.HasCashChange = true;
            }
            else
                LogMissingPropertyWarning(reportDate, "GrossCashFlow", warnings);

            if ((rawCashFlowReport.FirstPresent("NetIssuancePaymentsOfDebt", "NetLongTermDebtIssuance")
                    ?? CalcConsecutiveBalanceSheetsChangeInDebt(reportDate, warnings)) is decimal netIssuanceOfDebt)
                cashFlowReport.NetIssuanceOfDebt = netIssuanceOfDebt;
            else
                LogMissingPropertyWarning(reportDate, "NetIssuanceOfDebt", warnings);

            // As Abs: a payment, whatever sign TMX gives it (9 rows on the 2026-11-28 data are negative; M-17 (d)).
            if (rawCashFlowReport.HasValue("CashDividendsPaid"))
                cashFlowReport.DividendsPaid = Math.Abs(rawCashFlowReport["CashDividendsPaid"]!.Value);

            if (rawCashFlowReport.HasValue("NetCommonStockIssuance"))
            {
                cashFlowReport.NetIssuanceOfStock = rawCashFlowReport["NetCommonStockIssuance"]!.Value;
            }
            else
            {
                LogMissingPropertyWarning(reportDate, "NetIssuanceOfStock", warnings);
            }

            if (rawCashFlowReport.HasValue("NetPreferredStockIssuance"))
            {
                cashFlowReport.NetIssuanceOfPreferredStock = rawCashFlowReport["NetPreferredStockIssuance"]!.Value;
            }
            else
            {
                LogMissingPropertyWarning(reportDate, "NetIssuanceOfPreferredStock", warnings);
            }

            if ((rawCashFlowReport["ChangeInWorkingCapital"]
                    ?? CalcConsecutiveBalanceSheetsChangeInWorkingCapital(reportDate, warnings)) is decimal changeInWorkingCapital)
                cashFlowReport.ChangeInWorkingCapital = changeInWorkingCapital;
            else
                LogMissingPropertyWarning(reportDate, "ChangeInWorkingCapital", warnings);

            SetDepreciationAmortizationAndDepletion(reportDate, rawCashFlowReport, cashFlowReport, warnings);
            SetNetPPEPurchaseAndSale(reportDate, rawCashFlowReport, cashFlowReport, warnings);

            if (rawCashFlowReport.HasValue("DeferredTax"))
                cashFlowReport.DeferredTax = rawCashFlowReport["DeferredTax"]!.Value;
            else
                LogMissingPropertyWarning(reportDate, "deferredTax", warnings);

            if (rawCashFlowReport.HasValue("OtherNonCashItems"))
                cashFlowReport.OtherNonCashItems = rawCashFlowReport["OtherNonCashItems"]!.Value;
            else
                LogMissingPropertyWarning(reportDate, "otherNonCashItems", warnings);

            _annualProcessedCashFlowItems.Add(reportDate, cashFlowReport);
        }

        RemoveStatementsThatAreNotAFullYear();
        UseCapExFiledAsInvestments();
        LimitPPESalesToTheMedianYear();
        EstimateMissingRetainedEarnings();

        // Only the statements that count (V12), so another company's or a duplicated statement adds nothing. Only years
        // after the oldest balance sheet, up to the current one, are added back: dividends and buybacks on or before the
        // oldest snapshot are already in OldestRetainedEarnings (review P8), and later ones are not in
        // CurRetainedEarnings. The same window as EstimateMissingRetainedEarnings.
        decimal addBacks = 0;
        foreach ((DateOnly reportDate, CashFlowItem item) in _annualProcessedCashFlowItems)
        {
            bool inAdjustmentWindow = (_oldestReportDate is not DateOnly oldest || reportDate > oldest)
                && (_mostRecentReportDate is not DateOnly current || reportDate <= current);
            if (inAdjustmentWindow)
                addBacks += item.DividendsPaid - item.NetIssuanceOfStock - item.NetIssuanceOfPreferredStock;
        }
        CurAdjustedRetainedEarnings = CurRetainedEarnings + addBacks;
    }

    /// <summary>
    /// Return on equity over matched annual years (B11, decisions 8 and 24): Σ numerator / Σ average equity, where a
    /// year's average equity is the mean of its opening and closing annual equity. Annual balance sheets only.
    /// ROE (CF) uses net cash flow + dividends in the years that count for them (V9); ROE (OE) owner earnings in the years that count for them.
    /// </summary>
    private void CalcReturnOnEquityInputs()
    {
        (RoeCashFlowNumerator, RoeCashFlowEquity) =
            CalcReturnOnEquityInputs(item => item.IsUsableForNetCashFlow, item => item.NetCashFlow + item.DividendsPaid);
        (RoeOwnerEarningsNumerator, RoeOwnerEarningsEquity) =
            CalcReturnOnEquityInputs(item => item.IsUsableForOwnerEarnings, item => item.OwnerEarnings);
        RoeOwnerEarningsByYear = [.. MatchedRoeYears(item => item.IsUsableForOwnerEarnings)
            .Select(y => new AnnualReturnOnEquity(y.Date, y.AverageEquity > 0 ? y.Item.OwnerEarnings / y.AverageEquity : null))
            .Reverse()];
    }

    /// <summary>
    /// The figures of the newest annual cash-flow statement that is a full year after the one before (V12). Null when it is
    /// old; owner earnings also when the statement doesn't count for them, and net cash flow when the statement is nearly
    /// empty. The year before is not used in its place: it would not be recent (V2, V6).
    /// </summary>
    private void CalcLatestYear()
    {
        if (_annualProcessedCashFlowItems.Count == 0)
            return;

        (DateOnly latest, CashFlowItem item) = _annualProcessedCashFlowItems.Last();
        IEnumerable<SortedDictionary<DateOnly, RawReportDataMap>> otherReports = [
            _annualRawIncomeStatements, _annualRawBalanceSheets,
            _nonAnnualRawCashFlowReports, _nonAnnualRawIncomeStatements, _nonAnnualRawBalanceSheets];
        bool isOld = otherReports.Any(reports => reports.Count > 0
            && reports.Keys.Last().DayNumber - latest.DayNumber > MaxDaysFromLatestYearToNewestReport);
        if (isOld)
            return;

        if (item.IsUsableForOwnerEarnings)
            LatestOwnerEarnings = item.OwnerEarnings;
        if (item.HasOperatingFigures)
            LatestNetCashFlow = item.NetCashFlow;
    }

    private (decimal? Numerator, decimal? Equity) CalcReturnOnEquityInputs(
        Func<CashFlowItem, bool> isRoeYear, Func<CashFlowItem, decimal> numeratorOf)
    {
        List<KeyValuePair<DateOnly, CashFlowItem>> years = [.. _annualProcessedCashFlowItems.Where(kv => isRoeYear(kv.Value))];
        if (years.Count == 0)
            return (null, null);

        decimal numeratorSum = 0;
        decimal equitySum = 0;
        int matchedYears = 0;
        foreach ((_, CashFlowItem item, decimal averageEquity) in MatchedRoeYears(isRoeYear))
        {
            numeratorSum += numeratorOf(item);
            equitySum += averageEquity;
            matchedYears++;
        }

        if (matchedYears >= 2)
            return (numeratorSum, equitySum);

        // Fewer than 2 usable years: the average over all the ROE's years / the latest annual equity.
        RawReportDataMap? latestWithEquity = _annualRawBalanceSheets.Values.LastOrDefault(bs => bs.HasValue("StockholdersEquity"));
        if (latestWithEquity is null)
            return (null, null);
        return (years.Average(kv => numeratorOf(kv.Value)), latestWithEquity["StockholdersEquity"]);
    }

    /// <summary>
    /// The ROE years, oldest first (B11, decision 24): annual cash flow years that pass <paramref name="isRoeYear"/>
    /// and have closing equity. A year's average equity is the mean of its opening and closing annual equity; the
    /// opening is the latest annual balance sheet at least <see cref="MinDaysBetweenAnnualBalanceSheets"/> days earlier, and counts
    /// only if it is at most <see cref="MaxDaysBetweenAnnualBalanceSheets"/> days earlier and has equity.
    /// </summary>
    private IEnumerable<(DateOnly Date, CashFlowItem Item, decimal AverageEquity)> MatchedRoeYears(Func<CashFlowItem, bool> isRoeYear)
    {
        foreach ((DateOnly date, CashFlowItem item) in _annualProcessedCashFlowItems)
        {
            if (!isRoeYear(item))
                continue;

            // A year without closing equity is skipped.
            if (!_annualRawBalanceSheets.TryGetValue(date, out RawReportDataMap? closingSheet)
                || closingSheet["StockholdersEquity"] is not decimal closing)
            {
                continue;
            }

            // A sheet less than a year earlier is passed over: another company's or an interim one (IMG, V12).
            KeyValuePair<DateOnly, RawReportDataMap> opening = _annualRawBalanceSheets
                .LastOrDefault(kv => date.DayNumber - kv.Key.DayNumber >= MinDaysBetweenAnnualBalanceSheets);
            int daysBetween = date.DayNumber - opening.Key.DayNumber;
            decimal averageEquity = opening.Value is not null
                && daysBetween is >= MinDaysBetweenAnnualBalanceSheets and <= MaxDaysBetweenAnnualBalanceSheets
                && opening.Value["StockholdersEquity"] is decimal openingEquity
                    ? (openingEquity + closing) / 2
                    : closing;

            yield return (date, item, averageEquity);
        }
    }

    // V5 data guards, each found in a trace on the dev copy (2026-11-23, "TSX Scoring Model Improvements" 2.5).
    private const decimal NetIncomeMatchesEps = 0.15M;      // net income to common within 15% of diluted EPS x shares
    private const decimal NetIncomeMatchesEpsLoosely = 0.25M; // without a cash-flow figure to break the tie
    private const decimal NetIncomeMatchesCashFlow = 0.50M;
    private const decimal MinPlausibleShares = 0.5M;         // a share count outside 0.5-2x the current one is wrong (BNS 2024-25)
    private const decimal MaxPlausibleShares = 2M;
    private const decimal GainsAtMostOfNetIncome = 0.75M;    // above: not a gain on a sale (GWO, IAG, SFC)

    /// <summary>
    /// V5: the financial scorecard's inputs, one year per annual balance sheet with an income statement and a cash-flow
    /// statement that counts (V12). A year's opening is the latest sheet at least a year earlier, used up to 400 days.
    /// </summary>
    private void CalcFinancialInputs()
    {
        if (_annualRawBalanceSheets.Count == 0)
            return;

        var years = new List<FinancialYear>();
        foreach ((DateOnly date, RawReportDataMap sheet) in _annualRawBalanceSheets)
        {
            if (!_annualProcessedCashFlowItems.ContainsKey(date)
                || !_annualRawIncomeStatements.TryGetValue(date, out RawReportDataMap? income)
                || !_annualRawCashFlowReports.TryGetValue(date, out RawReportDataMap? cash))
            {
                continue;
            }

            KeyValuePair<DateOnly, RawReportDataMap> openingSheet = _annualRawBalanceSheets
                .LastOrDefault(kv => date.DayNumber - kv.Key.DayNumber >= MinDaysBetweenAnnualBalanceSheets);
            RawReportDataMap? opening = openingSheet.Value is not null
                && date.DayNumber - openingSheet.Key.DayNumber <= MaxDaysBetweenAnnualBalanceSheets ? openingSheet.Value : null;
            RawReportDataMap? openingIncome = opening is not null
                && _annualRawIncomeStatements.TryGetValue(openingSheet.Key, out RawReportDataMap? oi) ? oi : null;

            decimal? netIncome = ReconcileNetIncome(income, cash);
            decimal dividends = CommonDividendsOf(cash);
            decimal? economic = null;
            decimal? averageEquity = null;
            if (opening?["StockholdersEquity"] is decimal openingEquity && sheet["StockholdersEquity"] is decimal closingEquity)
            {
                EconomicEarningsResult result = EconomicEarnings(openingEquity, closingEquity, opening, sheet, income, openingIncome, cash, dividends);
                economic = result.Economic;
                averageEquity = result.AverageEquity;
                if (result.Guarded)
                {
                    decimal aociChange = opening[AociKey] is decimal a0 && sheet[AociKey] is decimal a1 ? a1 - a0 : 0;
                    _economicEarningsGuards[date] = new EconomicEarningsGuard(result.Economic, aociChange);
                }
            }

            decimal gains = SaleGainsOf(cash, netIncome);

            years.Add(new FinancialYear(date, netIncome - gains, economic - gains, averageEquity, dividends));
        }

        RawReportDataMap latest = _annualRawBalanceSheets.Values.Last();
        decimal? equityToAssets = latest["StockholdersEquity"] is decimal equity && latest["TotalAssets"] is decimal assets
            && assets - (latest["SeparateAccountAssets"] ?? 0) is > 0 and decimal netAssets
                ? 100M * equity / netAssets
                : null;
        decimal? tangible = null;
        if (CurTotalShareholdersEquity is decimal current)
        {
            // Intangibles over half of equity are the provider's mistake (GWO, FFH), not intangibles
            decimal intangibles = CurIntangibles > 0.5M * current ? 0 : CurIntangibles;
            tangible = current - (latest["PreferredStock"] ?? 0) - CurGoodwill - intangibles;
        }
        Financial = new FinancialInputs(years, equityToAssets, tangible);
    }

    /// <summary>
    /// Net income to common, when it agrees with diluted EPS x shares; otherwise whichever of the two is closer to the
    /// cash-flow statement's net income, if close enough (SLF, IAG, POW 2023 are wrong on the income statement, BNS
    /// 2024-25 on EPS). Null when they can't be reconciled.
    /// </summary>
    internal static decimal? ReconcileNetIncome(RawReportDataMap income, RawReportDataMap cash)
    {
        static bool Close(decimal a, decimal b, decimal tolerance) => Math.Abs(a - b) <= tolerance * Math.Max(Math.Abs(a), Math.Abs(b));

        if (income.FirstPresent("NetIncomeCommonStockholders", "NetIncome") is not decimal netIncome)
            return null;
        decimal? cashFlowNetIncome = cash["NetIncomeFromContinuingOperations"];
        if ((income.FirstPresent("DilutedEPS", "BasicEPS") * income.FirstPresent("DilutedAverageShares", "BasicAverageShares")) is not decimal byEps)
        {
            return cashFlowNetIncome is decimal c && c != 0 && !Close(netIncome, c, NetIncomeMatchesCashFlow) ? null : netIncome;
        }
        if (Close(netIncome, byEps, NetIncomeMatchesEps))
            return netIncome;
        if (cashFlowNetIncome is not decimal cashFlow || cashFlow == 0)
            return Close(netIncome, byEps, NetIncomeMatchesEpsLoosely) ? netIncome : null;
        decimal pick = Math.Abs(netIncome - cashFlow) <= Math.Abs(byEps - cashFlow) ? netIncome : byEps;
        return Close(pick, cashFlow, NetIncomeMatchesCashFlow) ? pick : null;
    }

    /// <summary>
    /// Gains on businesses and property sold (negative in the cash-flow statement), which are not earnings; 0 when they
    /// are over 75% of the year's net income, which is not a gain on a sale (GWO, IAG, SFC).
    /// </summary>
    internal static decimal SaleGainsOf(RawReportDataMap cash, decimal? netIncome)
    {
        decimal gains = -Math.Min(0, cash["GainLossOnSaleOfBusiness"] ?? 0) - Math.Min(0, cash["GainLossOnSaleOfPPE"] ?? 0);
        return gains > GainsAtMostOfNetIncome * Math.Abs(netIncome ?? 0) ? 0 : gains;
    }

    /// <summary>Common dividends paid, as Abs: CommonStockDividendPaid, else all cash dividends; 0 when neither.</summary>
    internal static decimal CommonDividendsOf(RawReportDataMap cash) =>
        Math.Abs(cash.FirstPresent("CommonStockDividendPaid", "CashDividendsPaid") ?? 0);

    /// <summary>
    /// A year's economic earnings and average common equity (V5). From the share counts instead when cash was raised
    /// without new shares (GSY 2023-24); null when many shares were issued without the cash for them, for a takeover (NA 2025).
    /// </summary>
    private EconomicEarningsResult EconomicEarnings(
        decimal openingEquity, decimal closingEquity, RawReportDataMap opening, RawReportDataMap closing,
        RawReportDataMap income, RawReportDataMap? openingIncome, RawReportDataMap cash, decimal dividends)
    {
        decimal openingPreferred = opening["PreferredStock"] ?? 0;
        decimal closingPreferred = closing["PreferredStock"] ?? 0;
        // A preferred figure in one of the two years only is a gap in the data, not a redemption
        decimal preferredInBoth = Math.Min(openingPreferred, closingPreferred);
        (decimal p0, decimal p1) = openingPreferred > 0 && closingPreferred > 0 ? (openingPreferred, closingPreferred) : (0, 0);
        decimal averageEquity = (openingEquity - preferredInBoth + closingEquity - preferredInBoth) / 2;

        decimal issued = cash["NetCommonStockIssuance"] ?? 0;
        decimal economic = closingEquity - openingEquity + dividends - issued - (cash["NetPreferredStockIssuance"] ?? 0);

        decimal? shares = income.FirstPresent("DilutedAverageShares", "BasicAverageShares");
        decimal? openingShares = openingIncome?.FirstPresent("DilutedAverageShares", "BasicAverageShares");
        bool Plausible(decimal? count) => count is decimal c && CurNumShares > 0 && c / CurNumShares is >= MinPlausibleShares and <= MaxPlausibleShares;
        if (!Plausible(shares) || !Plausible(openingShares))
            return new EconomicEarningsResult(economic, averageEquity, Guarded: false);

        decimal s1 = shares!.Value, s0 = openingShares!.Value;
        bool guarded = false;
        if (issued > 0.1M * openingEquity && s1 < 1.05M * s0)
        {
            economic = ((closingEquity - p1) / s1 - (openingEquity - p0) / s0) * s1 + dividends;
            guarded = true;
        }
        if (s1 > 1.05M * s0 && issued < 0.8M * (s1 - s0) * openingEquity / s0)
            return new EconomicEarningsResult(null, averageEquity, Guarded: true);
        return new EconomicEarningsResult(economic, averageEquity, guarded);
    }

    /// <summary>
    /// The data provider leaves RetainedEarnings (with the rest of the equity breakdown) blank on many recent balance
    /// sheets. When the balance sheet a figure comes from lacks it, estimate it from the nearest annual balance sheet
    /// that has it, one annual cash flow year at a time with net income - dividends: forward for the current figure,
    /// backward for the oldest (decision 23). No estimate if a year in between has no net income.
    /// </summary>
    private void EstimateMissingRetainedEarnings()
    {
        if (CurRetainedEarnings is null && _mostRecentReportDate is DateOnly current)
        {
            KeyValuePair<DateOnly, RawReportDataMap> anchor = _annualRawBalanceSheets
                .LastOrDefault(kv => kv.Key <= current && kv.Value.HasValue("RetainedEarnings"));
            if (anchor.Value is not null)
            {
                decimal? estimate = anchor.Value["RetainedEarnings"];
                foreach ((DateOnly date, CashFlowItem item) in _annualProcessedCashFlowItems)
                {
                    if (date > anchor.Key && date <= current)
                        estimate += item.NetIncomeFromContinuingOperations - item.DividendsPaid;
                }
                CurRetainedEarnings = estimate;
                CurRetainedEarningsEstimated = estimate is not null;
            }
        }

        if (OldestRetainedEarnings is null && _oldestReportDate is DateOnly oldest)
        {
            KeyValuePair<DateOnly, RawReportDataMap> anchor = _annualRawBalanceSheets
                .FirstOrDefault(kv => kv.Key >= oldest && kv.Value.HasValue("RetainedEarnings"));
            if (anchor.Value is not null)
            {
                decimal? estimate = anchor.Value["RetainedEarnings"];
                foreach ((DateOnly date, CashFlowItem item) in _annualProcessedCashFlowItems)
                {
                    if (date > oldest && date <= anchor.Key)
                        estimate -= item.NetIncomeFromContinuingOperations - item.DividendsPaid;
                }
                OldestRetainedEarnings = estimate;
                OldestRetainedEarningsEstimated = estimate is not null;
            }
        }
    }

    /// <summary>
    /// Depreciation and amortization, counted once. DepreciationAndAmortization is the combined total, so it is
    /// preferred outright; otherwise Depreciation + Amortization. As a last resort DepreciationAmortizationDepletion
    /// is used, and then Depletion is not added separately, since it is already included.
    /// </summary>
    private static void SetDepreciationAmortizationAndDepletion(
        DateOnly reportDate, RawReportDataMap rawCashFlowReport, CashFlowItem cashFlowReport, IList<string> warnings)
    {
        bool hasDepletion = rawCashFlowReport.HasValue("Depletion");

        if (rawCashFlowReport.HasValue("DepreciationAndAmortization"))
        {
            cashFlowReport.DepreciationAndAmortization = rawCashFlowReport["DepreciationAndAmortization"]!.Value;
        }
        else if (rawCashFlowReport.HasValue("Depreciation") || rawCashFlowReport.HasValue("Amortization"))
        {
            cashFlowReport.DepreciationAndAmortization =
                (rawCashFlowReport["Depreciation"] ?? 0) + (rawCashFlowReport["Amortization"] ?? 0);
        }
        else if (rawCashFlowReport.HasValue("DepreciationAmortizationDepletion"))
        {
            cashFlowReport.DepreciationAndAmortization = rawCashFlowReport["DepreciationAmortizationDepletion"]!.Value;
            return; // Depletion is included
        }
        else
        {
            LogMissingPropertyWarning(reportDate, "depreciation and amortization", warnings);
        }

        // When DepreciationAmortizationDepletion equals the D&A figure, depletion is already inside it (decision 16).
        // When Depletion itself equals the D&A figure, the D&A figure is the depletion (B15, decision 27).
        bool depletionIncludedInDA = rawCashFlowReport["DepreciationAmortizationDepletion"] == cashFlowReport.DepreciationAndAmortization
            || rawCashFlowReport["Depletion"] == cashFlowReport.DepreciationAndAmortization;

        if (hasDepletion && !depletionIncludedInDA)
            cashFlowReport.Depletion = rawCashFlowReport["Depletion"]!.Value;
        else if (!hasDepletion)
            LogMissingPropertyWarning(reportDate, "depletion", warnings);
    }

    /// <summary>
    /// An annual report set at a month the company uses once, followed less than
    /// <see cref="MinDaysBetweenAnnualBalanceSheets"/> days later by a statement at its usual year-end month, is not one of
    /// its years (V12b): its cash flow, balance sheet and income statement are all left out, before V12 and before the
    /// oldest balance sheet is chosen. The usual month is the one most of its annual cash-flow statements end in; with a
    /// tie there is none. CF: another company's 2022-12-31 set before its fiscal 2023-03-31; OGI: a quarter filed as
    /// annual; DOO: fiscal 2023 also filed under 2022-12-31. A month used twice is an old year end (EQB), and an odd set
    /// after the usual month (an interim report filed as annual) is left to V12. A known limit: a change of year end with
    /// only one year at the old month stored looks the same, and that year is left out (none on the 2026-11-28 data).
    /// </summary>
    private void RemoveAnnualSetsReplacedAtTheUsualYearEnd()
    {
        List<DateOnly> dates = [.. _annualRawCashFlowReports.Keys];
        List<(int Month, int Count)> months = [.. dates.GroupBy(d => d.Month)
            .Select(g => (g.Key, g.Count())).OrderByDescending(m => m.Item2)];
        if (months.Count < 2 || months[0].Count == months[1].Count)
            return;

        int usualMonth = months[0].Month;
        foreach (DateOnly date in dates)
        {
            bool monthUsedOnce = months.Single(m => m.Month == date.Month).Count == 1;
            bool replacedSoonAfter = dates.Any(later => later.Month == usualMonth && later > date
                && later.DayNumber - date.DayNumber < MinDaysBetweenAnnualBalanceSheets);
            if (date.Month != usualMonth && monthUsedOnce && replacedSoonAfter)
            {
                _ = _annualRawCashFlowReports.Remove(date);
                _ = _annualRawBalanceSheets.Remove(date);
                _ = _annualRawIncomeStatements.Remove(date);
            }
        }
    }

    /// <summary>
    /// An annual statement counts only if it is at least <see cref="MinDaysBetweenAnnualBalanceSheets"/> after the last one
    /// that counted (V12). The provider also files the same report under two dates, interim reports, and in one case
    /// another company's as annual.
    /// </summary>
    private void RemoveStatementsThatAreNotAFullYear()
    {
        DateOnly? lastCounted = null;
        foreach (DateOnly date in _annualProcessedCashFlowItems.Keys.ToList())
        {
            if (lastCounted is DateOnly last && date.DayNumber - last.DayNumber < MinDaysBetweenAnnualBalanceSheets)
                _ = _annualProcessedCashFlowItems.Remove(date);
            else
                lastCounted = date;
        }
    }

    /// <summary>
    /// The provider files some companies' capex as investment purchases (V11): CVE 2023-25, SU 2025. A year with D&amp;A
    /// but no capex gets it from there, and so does a year of the same company whose capex key is nearly empty (CVE 2022).
    /// </summary>
    private void UseCapExFiledAsInvestments()
    {
        bool companyFilesCapExAsInvestments = false;
        foreach ((DateOnly reportDate, CashFlowItem item) in _annualProcessedCashFlowItems)
        {
            if (!item.HasCapExData && CapExFiledAsInvestments(_annualRawCashFlowReports[reportDate], item) is decimal capEx)
            {
                SetCapEx(item, capEx);
                companyFilesCapExAsInvestments = true;
            }
        }
        if (!companyFilesCapExAsInvestments)
            return;

        foreach ((DateOnly reportDate, CashFlowItem item) in _annualProcessedCashFlowItems)
        {
            // A year filled above is past this limit already: it has at least half of its D&A as capex.
            if (item.CapEx < 0.25M * (item.DepreciationAndAmortization + item.Depletion)
                && CapExFiledAsInvestments(_annualRawCashFlowReports[reportDate], item) is decimal capEx)
            {
                SetCapEx(item, item.NetPPEPurchaseAndSale + capEx);
            }
        }

        static void SetCapEx(CashFlowItem item, decimal capEx)
        {
            item.NetPPEPurchaseAndSale = capEx;
            item.PPEPurchases = capEx;
            item.HasCapExData = true;
        }
    }

    /// <summary>
    /// The investment purchases of a year that look like its capex (negative): the same amount under three keys, where
    /// securities or property companies differ, and 50-200% of D&amp;A. Null otherwise.
    /// </summary>
    internal static decimal? CapExFiledAsInvestments(RawReportDataMap statement, CashFlowItem item)
    {
        decimal depreciation = item.DepreciationAndAmortization + item.Depletion;
        return depreciation > 0
            && statement["NetInvestmentPropertiesPurchaseAndSale"] is decimal purchases
            && purchases == statement["NetInvestmentPurchaseAndSale"]
            && purchases == statement["PurchaseOfInvestment"]
            && -purchases >= 0.5M * depreciation
            && -purchases <= 2M * depreciation
                ? purchases
                : null;
    }

    /// <summary>
    /// PP&amp;E sales reduce capex only up to the company's median year (V7): a one-off asset sale is not earnings,
    /// while regular equipment sales are part of the business. Without purchases to set sales against, a net sale
    /// counts as no capex.
    /// </summary>
    private void LimitPPESalesToTheMedianYear()
    {
        if (_annualProcessedCashFlowItems.Count == 0)
            return;

        decimal[] sales = [.. _annualProcessedCashFlowItems.Values.Select(item => item.PPESales).Order()];
        decimal medianSales = (sales[(sales.Length - 1) / 2] + sales[sales.Length / 2]) / 2;

        foreach (CashFlowItem item in _annualProcessedCashFlowItems.Values)
        {
            decimal limit = item.PPEPurchases is decimal purchases ? purchases + Math.Min(item.PPESales, medianSales) : 0;
            item.NetPPEPurchaseAndSale = Math.Min(item.NetPPEPurchaseAndSale, limit);
        }
    }

    /// <summary>
    /// Net PP&amp;E purchases and sales, negative for a net outflow. Uses NetPPEPurchaseAndSale, or
    /// PurchaseOfPPE + SaleOfPPE when that is the larger outflow (NetPPEPurchaseAndSale sometimes misses most of
    /// the purchases; decisions 14 and 21). Falls back to PurchaseOfPPE + SaleOfPPE, then PurchaseOfPPE alone, then
    /// -CapitalExpenditureReported (which is reported as a positive amount), then CapitalExpenditure (negative; V11).
    /// </summary>
    private static void SetNetPPEPurchaseAndSale(
        DateOnly reportDate, RawReportDataMap rawCashFlowReport, CashFlowItem cashFlowReport, IList<string> warnings)
    {
        cashFlowReport.HasCapExData = true;

        decimal ppeSale = rawCashFlowReport["SaleOfPPE"] ?? 0;
        cashFlowReport.PPESales = Math.Max(ppeSale, 0);
        if (rawCashFlowReport["PurchaseOfPPE"] is decimal purchase)
        {
            decimal purchases = purchase + Math.Min(ppeSale, 0);
            cashFlowReport.PPEPurchases = rawCashFlowReport["NetPPEPurchaseAndSale"] is decimal net ? Math.Min(net, purchases) : purchases;
        }

        if (rawCashFlowReport.HasValue("NetPPEPurchaseAndSale") && rawCashFlowReport.HasValue("PurchaseOfPPE"))
            cashFlowReport.NetPPEPurchaseAndSale = Math.Min(
                rawCashFlowReport["NetPPEPurchaseAndSale"]!.Value,
                rawCashFlowReport["PurchaseOfPPE"]!.Value + (rawCashFlowReport["SaleOfPPE"] ?? 0));
        else if (rawCashFlowReport.HasValue("NetPPEPurchaseAndSale"))
        {
            // With no PurchaseOfPPE to check it against, a non-negative NetPPEPurchaseAndSale (a net sale) is not
            // trusted: it often misses the purchases. Use CapitalExpenditureReported if present; otherwise the year
            // has no capex data, and is left out of the owner-earnings average if it has D&A (decision 21).
            decimal netPPE = rawCashFlowReport["NetPPEPurchaseAndSale"]!.Value;
            if (netPPE >= 0 && rawCashFlowReport.HasValue("CapitalExpenditureReported"))
            {
                cashFlowReport.NetPPEPurchaseAndSale = -rawCashFlowReport["CapitalExpenditureReported"]!.Value;
            }
            else
            {
                cashFlowReport.NetPPEPurchaseAndSale = netPPE;
                cashFlowReport.HasCapExData = netPPE < 0;
            }
        }
        else if (rawCashFlowReport.HasValue("PurchaseOfPPE") && rawCashFlowReport.HasValue("SaleOfPPE"))
            cashFlowReport.NetPPEPurchaseAndSale = rawCashFlowReport["PurchaseOfPPE"]!.Value + rawCashFlowReport["SaleOfPPE"]!.Value;
        else if (rawCashFlowReport.HasValue("PurchaseOfPPE"))
            cashFlowReport.NetPPEPurchaseAndSale = rawCashFlowReport["PurchaseOfPPE"]!.Value;
        else if (rawCashFlowReport.HasValue("CapitalExpenditureReported"))
            cashFlowReport.NetPPEPurchaseAndSale = -rawCashFlowReport["CapitalExpenditureReported"]!.Value;
        else if (rawCashFlowReport["CapitalExpenditure"] is decimal capEx and < 0)
            cashFlowReport.NetPPEPurchaseAndSale = capEx;
        else
        {
            cashFlowReport.HasCapExData = false;
            LogMissingPropertyWarning(reportDate, "NetPPEPurchaseAndSale", warnings);
        }
    }

    /// <summary>
    /// Get the difference in debt between balance sheets for the given report date and the one balance sheet before it.
    /// </summary>
    private decimal? CalcConsecutiveBalanceSheetsChangeInDebt(DateOnly reportDate, IList<string> warnings)
    {
        (RawReportDataMap? prevReport, RawReportDataMap? thisReport) = GetThisAndPrevBalanceSheets(reportDate);

        if (prevReport is null || thisReport is null)
        {
            return null;
        }

        decimal? prevDebt = FirstPresentOrWarn(prevReport, "Balance sheet", reportDate, warnings, LongTermDebtKeys);
        decimal? curDebt = FirstPresentOrWarn(thisReport, "Balance sheet", reportDate, warnings, LongTermDebtKeys);

        decimal? debtDiff = null;
        if (prevDebt is not null && curDebt is not null)
            debtDiff = curDebt - prevDebt;

        return debtDiff;
    }

    /// <summary>
    /// Get the difference in working capital between balance sheets for the given report date and the one balance sheet before it.
    /// </summary>
    private decimal? CalcConsecutiveBalanceSheetsChangeInWorkingCapital(DateOnly reportDate, IList<string> warnings)
    {
        (RawReportDataMap? prevReport, RawReportDataMap? thisReport) = GetThisAndPrevBalanceSheets(reportDate);

        if (prevReport is null || thisReport is null)
            return null;

        decimal? prevWorkingCapital = CalcWorkingCapitalFromRawBalanceSheet(reportDate, prevReport, warnings);
        decimal? curWorkingCapital = CalcWorkingCapitalFromRawBalanceSheet(reportDate, thisReport, warnings);

        // Cash-flow convention: an increase in working capital consumes cash, so it is negative.
        decimal? changeInWorkingCapital = null;
        if (prevWorkingCapital is not null && curWorkingCapital is not null)
            changeInWorkingCapital = prevWorkingCapital - curWorkingCapital;

        return changeInWorkingCapital;
    }

    private decimal? CalcIncomeStatement_NetIncomeFromContinuingOperations(DateOnly reportDate, IList<string> warnings)
    {
        var rpt = GetMatchingIncomeStatementByReportDate(reportDate);
        if (rpt is null)
            return null;

        return FirstPresentOrWarn(rpt, "Income statement", reportDate, warnings, "NetIncomeContinuousOperations");
    }

    private (RawReportDataMap? prevReport, RawReportDataMap? thisReport) GetThisAndPrevBalanceSheets(DateOnly reportDate)
    {
        RawReportDataMap? prevReport = null;
        RawReportDataMap? thisReport = null;

        foreach ((DateOnly d, RawReportDataMap rpt) in _annualRawBalanceSheets)
        {
            if (d < reportDate)
                prevReport = rpt;
            else if (d == reportDate)
                thisReport = rpt;
        }

        return (prevReport, thisReport);
    }

    private RawReportDataMap? GetMatchingIncomeStatementByReportDate(DateOnly reportDate)
    {
        _ = _annualRawIncomeStatements.TryGetValue(reportDate, out RawReportDataMap? value);
        return value;
    }

    /// <summary>
    /// The value of the first of <paramref name="keys"/> in the statement; null, with a warning naming the keys, when
    /// none is there. The report date is the cash flow year being processed, also for the previous balance sheet.
    /// </summary>
    private static decimal? FirstPresentOrWarn(
        RawReportDataMap statement, string statementName, DateOnly reportDate, IList<string> warnings, params ReadOnlySpan<string> keys)
    {
        decimal? value = statement.FirstPresent(keys);
        if (value is null)
        {
            var quotedKeys = new List<string>(keys.Length);
            foreach (string key in keys)
                quotedKeys.Add($"'{key}'");
            warnings.Add($"{statementName}(report date: {reportDate}) missing property {string.Join(" and ", quotedKeys)}");
        }
        return value;
    }

    /// <summary>
    /// Operating working capital: current assets excluding cash, minus current liabilities excluding current debt.
    /// A missing cash or current-debt key counts as 0.
    /// </summary>
    private static decimal? CalcWorkingCapitalFromRawBalanceSheet(DateOnly reportDate, RawReportDataMap rawBalanceSheet, IList<string> warnings)
    {
        decimal? currentAssets = FirstPresentOrWarn(rawBalanceSheet, "Balance sheet", reportDate, warnings, "CurrentAssets");
        decimal? currentLiabilities = FirstPresentOrWarn(rawBalanceSheet, "Balance sheet", reportDate, warnings, "CurrentLiabilities");

        if (currentAssets is null || currentLiabilities is null)
            return null;

        decimal cash = rawBalanceSheet.FirstPresent("CashCashEquivalentsAndShortTermInvestments", "CashAndCashEquivalents") ?? 0;
        decimal currentDebt = rawBalanceSheet.FirstPresent(ShortTermDebtKeys) ?? 0;

        return (currentAssets - cash) - (currentLiabilities - currentDebt);
    }

    private static void LogMissingPropertyWarning(DateOnly reportDate, string missingPropertyName, IList<string> warnings)
    {
        warnings.Add($"Missing property '{missingPropertyName}'. Report date: {reportDate}");
    }

    #endregion
}

/// <summary>An annual sheet's equity, for the plausibility guard.</summary>
/// <param name="Date">The sheet's date.</param>
/// <param name="Equity">Its stockholders' equity, as Abs.</param>
internal sealed record SheetEquity(DateOnly Date, decimal Equity);
