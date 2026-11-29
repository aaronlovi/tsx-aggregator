import { Component, OnDestroy, OnInit, ChangeDetectionStrategy } from '@angular/core';
import { CompanySummary, FINANCIAL_COLUMN_TOOLTIPS } from '../models/company.summary';
import { PagingData } from '../models/paging_data';
import { CompanyService } from '../services/company.service';

@Component({
    selector: 'app-all-companies',
    templateUrl: './all-companies.component.html',
    styleUrls: ['./all-companies.component.scss'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class AllCompaniesComponent implements OnInit, OnDestroy {
    displayedColumns: string[] = [
        'instrumentSymbol',
        'companyName',
        'scorecard',
        'pricePerShare',
        'maxPrice',
        'percentageUpside',
        'marketCap',
        'estimatedNextYearTotalReturnPercentageFromCashFlow',
        'estimatedNextYearTotalReturnPercentageOwnerEarnings',
        'roeFromCashFlow',
        'roeFromOwnerEarnings',
        'overallScore'
    ];
    /** Tooltips for a financial company's figures in the return and ROE columns. */
    readonly financialTooltips = FINANCIAL_COLUMN_TOOLTIPS;
    companies: CompanySummary[] = [];
    loading: boolean = false;
    errorMsg: string = '';
    pagingData: PagingData | null = null;
    pageSize: number = 30;
    lastUpdated: Date | null = null;
    now: Date = new Date();
    nextAutoRefreshTime: Date | null = null;
    private timerInterval: ReturnType<typeof setInterval> | null = null;
    private static readonly AUTO_REFRESH_MS = 10 * 60 * 1000;

    constructor(
        private companyService: CompanyService
    ) { }

    ngOnInit() {
        this.loadPage(1);
        this.timerInterval = setInterval(() => {
            this.now = new Date();
            this.autoRefreshIfScheduleElapsed();
        }, 1000);
    }

    ngOnDestroy() {
        if (this.timerInterval) {
            clearInterval(this.timerInterval);
        }
    }

    loadPage(pageNumber: number) {
        this.companies = [];
        this.loading = true;
        this.errorMsg = '';

        this.companyService.getAllCompanies(pageNumber, this.pageSize).subscribe({
            next: (data: any) => {
                this.pagingData = new PagingData(
                    data.pagingData.totalItems,
                    data.pagingData.pageNumber,
                    data.pagingData.pageSize
                );
                this.companies = data.companies.map((item: any) => new CompanySummary(item));
                this.loading = false;
                this.lastUpdated = new Date();
                this.scheduleNextAutoRefresh();
            },
            error: (error: any) => {
                this.errorMsg = 'An error occurred while fetching companies data';
                this.loading = false;
            }
        });
    }

    private scheduleNextAutoRefresh() {
        this.nextAutoRefreshTime = new Date(Date.now() + AllCompaniesComponent.AUTO_REFRESH_MS);
    }

    private autoRefreshIfScheduleElapsed() {
        if (!this.nextAutoRefreshTime || this.loading) return;
        if (this.now.getTime() >= this.nextAutoRefreshTime.getTime()) {
            this.refreshData();
        }
    }

    refreshData() {
        this.loadPage(this.pagingData ? this.pagingData.pageNumber : 1);
    }

    goToFirstPage() {
        this.loadPage(1);
    }

    goToPreviousPage() {
        if (!this.pagingData || this.pagingData.pageNumber <= 1) return;
        this.loadPage(this.pagingData.pageNumber - 1);
    }

    goToNextPage() {
        if (!this.pagingData || this.pagingData.pageNumber >= this.pagingData.numPages) return;
        this.loadPage(this.pagingData.pageNumber + 1);
    }

    goToLastPage() {
        if (!this.pagingData) return;
        this.loadPage(this.pagingData.numPages);
    }
}
