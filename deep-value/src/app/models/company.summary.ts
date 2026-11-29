/**
 * A row of the company lists (GET companies, companies/bottom, companies/all). Everything is computed by the
 * backend (CompanySummaryReport.cs). A null number means the source data didn't have the figure.
 */
import { ScoringState } from './company.details';

export class CompanySummary {
    exchange: string;
    instrumentSymbol: string;
    companyName: string;
    pricePerShare: number;
    curMarketCap: number | null;
    estimatedNextYearTotalReturnPercentageFromCashFlow: number | null;
    estimatedNextYearTotalReturnPercentageOwnerEarnings: number | null;
    overallScore: number;
    /** 'Rebuilding' or 'Failed': not scored yet, so overallScore 0 is no verdict. */
    scoringState: ScoringState;
    /** How many of the 16 checks had missing data (they earn no point). */
    notAvailableCount: number;
    maxPrice: number | null;
    percentageUpside: number | null;
    returnOnEquity_FromCashFlow: number | null;
    returnOnEquity_FromOwnerEarnings: number | null;
    mostRecentAnnualReportDate: string | null;
    mostRecentQuarterlyReportDate: string | null;
    lastUpdatedDate: string | null;
    /** 'Ordinary', 'Bank', 'Lender', 'Insurer' or 'Investment'; null when not scored (or from an API before it). */
    scorecard: string | null;
    /** Financial scorecard only: ROE on net income (check 14), a fraction. */
    financialRoeNetIncome: number | null;
    /** Financial scorecard only: ROE on economic earnings (check 15), a fraction. */
    financialRoeEconomic: number | null;
    /** Financial scorecard only: average net income ÷ market cap (check 6), in percent. */
    financialEarningsYieldPct: number | null;
    /** Financial scorecard only: lower earnings ÷ market cap (check 7), in percent. */
    financialLowerEarningsYieldPct: number | null;

    constructor(item: any) {
        this.exchange = item.exchange;
        this.instrumentSymbol = item.instrumentSymbol;
        this.companyName = item.companyName;
        this.pricePerShare = item.pricePerShare;
        this.curMarketCap = item.curMarketCap ?? null;
        this.estimatedNextYearTotalReturnPercentageFromCashFlow = item.estimatedNextYearTotalReturnPercentage_FromCashFlow ?? null;
        this.estimatedNextYearTotalReturnPercentageOwnerEarnings = item.estimatedNextYearTotalReturnPercentage_FromOwnerEarnings ?? null;
        this.overallScore = item.overallScore;
        this.scoringState = item.scoringState;
        this.notAvailableCount = item.notAvailableCount ?? 0;
        this.maxPrice = item.maxPrice ?? null;
        this.percentageUpside = item.percentageUpside ?? null;
        this.returnOnEquity_FromCashFlow = item.returnOnEquity_FromCashFlow ?? null;
        this.returnOnEquity_FromOwnerEarnings = item.returnOnEquity_FromOwnerEarnings ?? null;
        this.mostRecentAnnualReportDate = item.mostRecentAnnualReportDate ?? null;
        this.mostRecentQuarterlyReportDate = item.mostRecentQuarterlyReportDate ?? null;
        this.lastUpdatedDate = item.lastUpdatedDate ?? null;
        this.scorecard = item.scorecard ?? null;
        this.financialRoeNetIncome = item.financialRoeNetIncome ?? null;
        this.financialRoeEconomic = item.financialRoeEconomic ?? null;
        this.financialEarningsYieldPct = item.financialEarningsYieldPct ?? null;
        this.financialLowerEarningsYieldPct = item.financialLowerEarningsYieldPct ?? null;
    }

    /**
     * On a financial scorecard (bank, lender, insurer, investment company) the lists' return and ROE columns show that
     * scorecard's own figures, marked: the ordinary ones play no part in its score (TSX Next Steps 3.7).
     */
    get isFinancial(): boolean {
        return this.scorecard !== null && this.scorecard !== 'Ordinary';
    }

    /** The first return column, in percent: est. return from cash flow, or the earnings yield (check 6). */
    get shownReturnFromCashFlow(): number | null {
        return this.isFinancial ? this.financialEarningsYieldPct : this.estimatedNextYearTotalReturnPercentageFromCashFlow;
    }

    /** The second return column, in percent: est. return from owner earnings, or the lower-earnings yield (check 7). */
    get shownReturnFromOwnerEarnings(): number | null {
        return this.isFinancial ? this.financialLowerEarningsYieldPct : this.estimatedNextYearTotalReturnPercentageOwnerEarnings;
    }

    /** The first ROE column, a fraction: ROE (CF), or ROE on net income (check 14). */
    get shownRoeFromCashFlow(): number | null {
        return this.isFinancial ? this.financialRoeNetIncome : this.returnOnEquity_FromCashFlow;
    }

    /** The second ROE column, a fraction: ROE (OE), or ROE on economic earnings (check 15). */
    get shownRoeFromOwnerEarnings(): number | null {
        return this.isFinancial ? this.financialRoeEconomic : this.returnOnEquity_FromOwnerEarnings;
    }
}

/** Tooltips for a financial company's figures in the lists' return and ROE columns. */
export const FINANCIAL_COLUMN_TOOLTIPS = {
    returnFromCashFlow: 'Financial scorecard: earnings yield, average net income ÷ market cap (check 6). Not a total return.',
    returnFromOwnerEarnings: 'Financial scorecard: lower earnings ÷ market cap (check 7). Not a total return.',
    roeFromCashFlow: 'Financial scorecard: ROE on net income (check 14).',
    roeFromOwnerEarnings: 'Financial scorecard: ROE on economic earnings, book value growth plus dividends (check 15).',
};
