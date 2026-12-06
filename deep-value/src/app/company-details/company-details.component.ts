import { Component, OnDestroy, OnInit, ChangeDetectionStrategy } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { Subscription } from 'rxjs';
import { CompanyService } from '../services/company.service';
import { CheckResult, CompanyDetails, FinancialCheck, FinancialGroup } from '../models/company.details';

/** A threshold's unit: as FinancialCheck's, or 'count' for a check's "n of m years". */
type ThresholdUnit = FinancialCheck['unit'] | 'count' | 'plain';

/** The ordinary checks' questions by check number; {t} is the core's threshold, in `unit`. */
const ORDINARY_CHECK_QUESTIONS: Record<number, { text: string, unit: ThresholdUnit }> = {
    1: { text: 'Is debt-to-equity {t}? Debt is long-term debt plus debt due within a year.', unit: 'plain' },
    2: { text: 'Is book value {t}? The floor is 150 million US dollars, in the currency of the price.', unit: 'money' },
    3: { text: 'Is price-to-book {t}?', unit: 'plain' },
    6: { text: 'Is next year\'s expected total return (from cash flow plus dividends) {t}, the max buy price\'s target?', unit: 'percent' },
    7: { text: 'Is next year\'s expected total return (from owner earnings: the lower of the average and the latest year) {t}, the max buy price\'s target?', unit: 'percent' },
    8: { text: 'Is next year\'s expected total return (from cash flow plus dividends) {t}? Greater would probably mean some data is inaccurate.', unit: 'percent' },
    9: { text: 'Is next year\'s expected total return (from owner earnings) {t}? Greater would probably mean some data is inaccurate.', unit: 'percent' },
    10: { text: 'Is debt-to-book {t}? Debt is long-term debt plus debt due within a year.', unit: 'plain' },
    12: { text: 'Have there been {t} years of annual reports?', unit: 'plain' },
    14: { text: 'Is ROE from cash flow {t}? It is net cash flow plus dividends, summed over the last 5 years that have the figure and an average equity, divided by the sum of those years\' average equity (opening plus closing, halved).', unit: 'percent' },
    15: { text: 'Is ROE from owner earnings {t}? It is owner earnings, summed over the last 5 years that have the figure and an average equity, divided by the sum of those years\' average equity (opening plus closing, halved).', unit: 'percent' },
    16: { text: 'Was ROE from owner earnings (that year\'s owner earnings divided by its average equity) 10% or more in enough of the usable years: {t}? With fewer usable years than the window, the same number of misses is allowed.', unit: 'plain' },
};

/** Check 7 for banks and lenders, whose lower earnings also take the latest year's net income. */
const LOWER_EARNINGS_WITH_LATEST = 'Lower earnings ÷ market value: the return on today\'s price in a weaker year. Lower earnings are the smallest of average net income, average economic earnings and the latest year\'s net income.';

/** Check 7 for insurers and investment companies. */
const LOWER_EARNINGS = 'Lower earnings ÷ market value: the return on today\'s price in a weaker year. Lower earnings are the smaller of average net income and average economic earnings.';

/** Check 16 for banks and lenders: a year passes on a return of 10% or more. */
const CONSISTENCY_ON_RETURN = 'In how many years economic earnings were at least 10% of that year\'s average equity, over the latest 3 to 5 years with figures. All but one year must pass; with fewer than 3 years it is n/a.';

/** Check 16 for insurers and investment companies: a year passes on economic earnings above zero. */
const CONSISTENCY_ON_SIGN = 'In how many years economic earnings were above zero, over the latest 3 to 5 years with figures. All but one year must pass; with fewer than 3 years it is n/a.';

/**
 * What each financial check measures, by check number: one text, or one per group where the check differs by group. The
 * thresholds are in the table's "Pass if" column, so the texts name them only where the group sets them.
 */
const FINANCIAL_CHECK_EXPLANATIONS: Record<number, string | Record<FinancialGroup, string>> = {
    1: {
        Bank: 'Equity as a share of total assets, from the latest annual report. A bank needs at least 5%.',
        Lender: 'Equity as a share of total assets, from the latest annual report. A lender needs at least 10%.',
        Insurer: 'Equity as a share of total assets, not counting the segregated funds it holds for policyholders, from the latest annual report. An insurer needs at least 5%.',
        Investment: 'Equity as a share of total assets, from the latest annual report. An investment company needs at least 30%.',
    },
    2: 'Tangible common equity: what common shareholders own, less goodwill and intangibles. It must be above 150 million US dollars, converted into the currency of the price.',
    3: 'Market value ÷ tangible common equity. The highest multiple allowed, between 0 and 3, rises with the company\'s return on equity (checks 14 and 15).',
    4: 'Average yearly net income to common shareholders over the last 5 years.',
    5: 'Average yearly economic earnings over the last 5 years: the change in common equity, plus dividends paid, minus money raised from new shares. Profit that stayed in the company or was paid out.',
    6: 'Average net income ÷ market value: the yearly return on today\'s price if earnings stay at their average.',
    7: { Bank: LOWER_EARNINGS_WITH_LATEST, Lender: LOWER_EARNINGS_WITH_LATEST, Insurer: LOWER_EARNINGS, Investment: LOWER_EARNINGS },
    8: 'Average net income ÷ market value, as in check 6. A return this high usually means the data is wrong or the market expects losses.',
    9: 'Average common dividends ÷ lower earnings (check 7): the share of earnings paid out.',
    10: 'Total economic earnings ÷ total net income over the same years: how much of the reported profit really shows up as equity or dividends.',
    11: 'Lifetime retained earnings (profits kept rather than paid out), with the last 5 years\' dividends and buybacks added back and new shares taken off.',
    12: 'Years of annual reports on file.',
    13: 'How fast economic earnings build equity each year, averaged over the years. Dividends paid count as growth; money from new shares does not.',
    14: 'Average net income ÷ average common equity over the last 5 years.',
    15: 'Average economic earnings ÷ average common equity over the last 5 years.',
    16: { Bank: CONSISTENCY_ON_RETURN, Lender: CONSISTENCY_ON_RETURN, Insurer: CONSISTENCY_ON_SIGN, Investment: CONSISTENCY_ON_SIGN },
};

/**
 * A threshold as the core states it ("≥ 8", "> 187500000 CAD"), in its unit: percent and times get their sign, years their
 * word, amounts of a million or more are written in millions or billions.
 */
function formatThreshold(threshold: string, unit: ThresholdUnit): string {
    const withAmounts = threshold.replace(/\d+(\.\d+)?/g, n => compactAmount(Number(n)) ?? n);
    switch (unit) {
        case 'percent': return withAmounts + '%';
        case 'times': return withAmounts + '×';
        case 'years': return withAmounts + ' years';
        default: return withAmounts;
    }
}

function compactAmount(value: number): string | null {
    const format = (v: number) => v.toLocaleString('en-US', { maximumFractionDigits: 2 });
    if (value >= 1e9)
        return format(value / 1e9) + ' billion';
    if (value >= 1e6)
        return format(value / 1e6) + ' million';
    return null;
}

/** The rate source's name for the attribution: the Bank of Canada, or the ECB's rates through Frankfurter. */
function rateSourceName(source: string | null): string {
    switch (source) {
        case 'boc': return 'the Bank of Canada';
        case 'frankfurter-ecb': return 'the European Central Bank (via Frankfurter)';
        default: return source ?? 'an unknown source';
    }
}

@Component({
    selector: 'app-company-details',
    templateUrl: './company-details.component.html',
    styleUrls: ['./company-details.component.scss'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class CompanyDetailsComponent implements OnInit, OnDestroy {
    exchange: string;
    instrumentSymbol: string;
    companyDetails?: CompanyDetails;
    loading: boolean;
    errorMsg: string;
    now: Date = new Date();

    private routeSub: Subscription | null = null;
    private timerInterval: ReturnType<typeof setInterval> | null = null;

    constructor(private companyService: CompanyService, private route: ActivatedRoute) {
        this.exchange = '';
        this.instrumentSymbol = '';
        this.companyDetails = undefined;
        this.loading = false;
        this.errorMsg = '';
    }

    ngOnInit(): void {
        this.routeSub = this.route.paramMap.subscribe(params => {
            this.exchange = params.get('exchange') || '';
            this.instrumentSymbol = params.get('instrumentSymbol') || '';

            if (this.isInputsValid()) {
                this.getCompanyDetails();
            } else {
                this.errorMsg = 'Invalid exchange or instrument symbol';
            }
        });

        // Keep the "Last Scraped" relative time ticking, like the list view.
        this.timerInterval = setInterval(() => {
            this.now = new Date();
        }, 1000);
    }

    ngOnDestroy(): void {
        if (this.routeSub) {
            this.routeSub.unsubscribe();
        }
        if (this.timerInterval) {
            clearInterval(this.timerInterval);
        }
    }

    /** 'Yes', 'No', or 'n/a' when the check's source data was missing. */
    checkLabel(result: CheckResult): string {
        switch (result) {
            case 'Pass': return 'Yes';
            case 'Fail': return 'No';
            default: return 'n/a';
        }
    }

    checkClass(result: CheckResult): Record<string, boolean> {
        return { no: result === 'Fail', na: result === 'NotAvailable' };
    }

    /**
     * An ordinary check's tooltip: its question with the core's pass condition (T8c), so check 2's floor is in the price's
     * currency and the ROE checks say ≥ 10%. Empty when the core sent no thresholds (a financial or unscored company,
     * whose ordinary rows are hidden).
     */
    ordinaryTooltip(check: number): string {
        const threshold = this.companyDetails?.ordinaryCheckThresholds?.[check - 1];
        const question = ORDINARY_CHECK_QUESTIONS[check];
        if (threshold === undefined || question === undefined)
            return '';
        return question.text.replace('{t}', formatThreshold(threshold, question.unit));
    }

    /** What a financial check measures, in words for the company's group; empty for a check number not known here. */
    financialTooltip(check: FinancialCheck, group: FinancialGroup): string {
        const explanation = FINANCIAL_CHECK_EXPLANATIONS[check.number];
        if (explanation === undefined)
            return '';
        return typeof explanation === 'string' ? explanation : explanation[group];
    }

    /** A financial check's pass condition in the unit of its figure. */
    financialThreshold(check: FinancialCheck): string {
        return formatThreshold(check.threshold, check.outOf === null ? check.unit : 'count');
    }

    /** What the figures' currency is and, when they were converted, at which month-end rate and from where; null when not converted. */
    currencyNote(): string | null {
        const d = this.companyDetails;
        if (!d)
            return null;
        if (d.fxMissing)
            return `Reported in ${d.reportingCurrency}; no exchange rate into the currency of the price was found, so the figures are in ${d.displayCurrency} and the checks against the price are n/a.`;
        if (d.currencyRateDate === null)
            return null;
        const rate = d.currencyRate.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 4 });
        return `Reported in ${d.reportingCurrency}; figures converted into ${d.displayCurrency} at ${rate}, the month-end rate of ${d.currencyRateDate} from ${rateSourceName(d.currencyRateSource)}.`;
    }

    /** Why the ordinary checks aren't shown; null when they are the score. */
    ordinaryNotScoredNote(): string | null {
        const d = this.companyDetails;
        if (!d || d.ordinaryCheckThresholds !== null)
            return null;
        switch (d.scoringState) {
            case 'Rebuilding': return 'Not scored yet: this company\'s figures are being rebuilt.';
            case 'Failed': return 'Not scored: the scoring core refused this company\'s data.';
            default: return d.financialScorecard ? 'Scored on the financial scorecard below.' : null;
        }
    }

    /** A financial check's figure in its unit; 'n/a' without one. */
    financialValue(check: FinancialCheck): string {
        if (check.value === null)
            return 'n/a';
        switch (check.unit) {
            case 'percent': return this.number(check.value, 1) + '%';
            case 'money': return (check.value < 0 ? '-$' : '$') + this.number(Math.abs(check.value), 0);
            case 'times': return this.number(check.value, 2) + '×';
            case 'ratio': return this.number(check.value, 2);
            case 'years': return check.outOf === null ? check.value + ' years' : check.value + ' of ' + check.outOf;
        }
    }

    private number(value: number, decimals: number): string {
        return value.toLocaleString('en-US', { minimumFractionDigits: decimals, maximumFractionDigits: decimals });
    }

    isInputsValid(): boolean {
        return !!this.exchange && !!this.instrumentSymbol;
    }
      
    getCompanyDetails(): void {
        this.loading = true;
        this.errorMsg = '';
        this.companyDetails = undefined;

        this.companyService.getCompanyDetails(this.exchange, this.instrumentSymbol)
            .subscribe((data: CompanyDetails) => {
                this.companyDetails = data;
                this.loading = false;
            },
            (error: any) => {
                if (error?.status === 404) {
                    this.errorMsg = `No data available yet for ${this.instrumentSymbol} on ${this.exchange}`;
                } else {
                    this.errorMsg = 'An error occurred while fetching company data';
                }
                this.loading = false;
            }
        );
    }
}
