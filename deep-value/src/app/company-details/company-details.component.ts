import { Component, OnDestroy, OnInit, ChangeDetectionStrategy } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { Subscription } from 'rxjs';
import { CompanyService } from '../services/company.service';
import { CheckResult, CompanyDetails, FinancialCheck } from '../models/company.details';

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
