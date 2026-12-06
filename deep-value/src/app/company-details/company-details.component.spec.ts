import { ComponentFixture, TestBed } from '@angular/core/testing';
import { NO_ERRORS_SCHEMA } from '@angular/core';
import { DATE_PIPE_DEFAULT_OPTIONS } from '@angular/common';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { of } from 'rxjs';

import { CompanyDetailsComponent } from './company-details.component';
import { CompanyService } from '../services/company.service';
import { RelativeTimePipe } from '../pipes/relative-time.pipe';
import { CompanyDetails } from '../models/company.details';
import detailsFixture from '../../testing/company-full-detail-report.json';
import missingDataFixture from '../../testing/company-full-detail-report-missing-data.json';
import financialFixture from '../../testing/company-full-detail-report-financial.json';

describe('CompanyDetailsComponent', () => {
  let component: CompanyDetailsComponent;
  let fixture: ComponentFixture<CompanyDetailsComponent>;
  let companyServiceSpy: { getCompanyDetails: ReturnType<typeof vi.fn> };

  beforeEach(() => {
    companyServiceSpy = { getCompanyDetails: vi.fn() };

    TestBed.configureTestingModule({
      // RelativeTimePipe is used in the template, so it must be declared here.
      declarations: [CompanyDetailsComponent, RelativeTimePipe],
      providers: [
        { provide: CompanyService, useValue: companyServiceSpy },
        // Toronto, whatever the machine's time zone
        { provide: DATE_PIPE_DEFAULT_OPTIONS, useValue: { timezone: '-0500' } },
        { provide: ActivatedRoute, useValue: { paramMap: of(convertToParamMap({ exchange: 'TSX', instrumentSymbol: 'EXMP' })) } },
      ],
      // Template uses Material table/tooltip elements not declared here.
      schemas: [NO_ERRORS_SCHEMA]
    });
    fixture = TestBed.createComponent(CompanyDetailsComponent);
    component = fixture.componentInstance;
  });

  afterEach(() => fixture.destroy());

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('shows the score sent by the backend', () => {
    // A score the raw inputs would not produce, to prove the page does not recompute it.
    const details = { ...detailsFixture, overallScore: 7 } as CompanyDetails;
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(details));

    fixture.detectChanges();

    expect(companyServiceSpy.getCompanyDetails).toHaveBeenCalledWith('TSX', 'EXMP');
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('7 / 16');
    expect(text).toContain('Example Corp');
  });

  it('shows the ROE consistency check with how many of the last years were over 10%', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(detailsFixture as CompanyDetails));

    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('ROE from Owner Earnings Consistent?');
    expect(root.querySelector('.roe-years')?.textContent).toContain('(4 of 5)');
  });

  it('shows the latest year under the averages', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(detailsFixture as CompanyDetails));

    fixture.detectChanges();

    const latest = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.latest-year'))
      .map(cell => cell.textContent?.trim());
    expect(latest).toEqual(['latest $20,000,000', 'latest $30,000,000', 'latest $95,000,000']);
  });

  it('shows n/a for a latest year that is missing', () => {
    const details = { ...detailsFixture, curDividendsPaid: null, latestNetCashFlow: null, latestOwnerEarnings: null } as CompanyDetails;
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(details));

    fixture.detectChanges();

    const latest = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.latest-year'))
      .map(cell => cell.textContent?.trim());
    expect(latest).toEqual(['latest n/a', 'latest n/a', 'latest n/a']);
  });

  it('shows a latest year of 0 or less as a figure', () => {
    const details = { ...detailsFixture, latestNetCashFlow: 0, latestOwnerEarnings: -5000000 } as CompanyDetails;
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(details));

    fixture.detectChanges();

    const latest = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.latest-year'))
      .map(cell => cell.textContent?.trim());
    expect(latest).toEqual(['latest $20,000,000', 'latest $0', 'latest -$5,000,000']);
  });

  it('shows the financial scorecard for a financial company', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(financialFixture as CompanyDetails));

    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.financial-scorecard h3')?.textContent?.trim()).toBe('Financial Scorecard (bank)');
    const rows = Array.from(root.querySelectorAll('.financial-scorecard tbody tr'));
    expect(rows).toHaveLength(16);
    const cells = (i: number) => Array.from(rows[i].querySelectorAll('td')).map(c => c.textContent?.replace(/\s+/g, ' ').trim());
    // The shared core's check names (T8a); T8c shows each check's threshold beside it.
    // The shared core's check names and thresholds (T8a, T8c), the threshold in the figure's unit
    expect(cells(0)).toEqual(['1', 'Capital', '≥ 5%', '6.2%', 'Yes']);
    expect(cells(1)).toEqual(['2', 'Size', '> 187.5 million CAD', '$1,150,000,000', 'Yes']);
    expect(cells(2)).toEqual(['3', 'Price', '≤ 1.38×', '1.74×', 'No']); // market cap ÷ tangible book, against the 1.38× multiple
    expect(cells(8)).toEqual(['9', 'Payout', '≤ 0.7', '0.38', 'Yes']); // a ratio, like its threshold
    expect(cells(11).slice(2)).toEqual(['≥ 4 years', '5 years', 'Yes']);
    expect(cells(15)).toEqual(['16', 'Consistency', '≥ 4 of 5 years', '3 of 5', 'No']);
    expect(root.querySelector('.score-source')?.textContent?.trim()).toBe('financial scorecard');
    expect(root.querySelector('.ordinary-not-scored')?.textContent?.trim()).toBe('Scored on the financial scorecard below.');
    expect(root.querySelectorAll('.ordinary-check-row')).toHaveLength(0); // its ordinary checks are n/a: hidden
  });

  it('explains every financial check on hover, in words that fit the company\'s group', () => {
    const details = structuredClone(financialFixture) as CompanyDetails;
    const scorecard = details.financialScorecard!;
    const explain = (group: typeof scorecard.group, n: number) => {
      scorecard.group = group;
      return component.financialTooltip(scorecard.checks[n - 1], group);
    };

    for (const group of ['Bank', 'Lender', 'Insurer', 'Investment'] as const)
      for (let n = 1; n <= 16; n++)
        expect(explain(group, n).length, `${group} check ${n}`).toBeGreaterThan(20);
    expect(explain('Bank', 1)).toContain('5%');
    expect(explain('Lender', 1)).toContain('10%');
    expect(explain('Insurer', 1)).toContain('segregated funds');
    expect(explain('Investment', 1)).toContain('30%');
    expect(explain('Bank', 7)).toContain('latest year');
    expect(explain('Insurer', 7)).not.toContain('latest year');
    expect(explain('Lender', 16)).toContain('10%');
    expect(explain('Investment', 16)).toContain('above zero');
  });

  it('puts the explanation on each financial check name, marked as hoverable', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(financialFixture as CompanyDetails));
    fixture.detectChanges();

    const names = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.financial-scorecard__check .has-tooltip'));
    expect(names).toHaveLength(16);
    const scorecard = (financialFixture as CompanyDetails).financialScorecard!;
    expect(names[15].textContent?.trim()).toBe('Consistency');
    expect((names[15] as unknown as { matTooltip?: string }).matTooltip)
      .toBe(component.financialTooltip(scorecard.checks[15], scorecard.group));
  });

  it('has no financial scorecard for other companies', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(detailsFixture as CompanyDetails));

    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.financial-scorecard')).toBeNull();
    expect(root.querySelector('.score-source')).toBeNull();
    expect(root.querySelector('.ordinary-not-scored')).toBeNull();
  });

  it('shows n/a for a financial check without a figure', () => {
    const details = structuredClone(financialFixture) as CompanyDetails;
    details.financialScorecard!.checks[0] = { ...details.financialScorecard!.checks[0], value: null, result: 'NotAvailable' };
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(details));

    fixture.detectChanges();

    const first = (fixture.nativeElement as HTMLElement).querySelector('.financial-scorecard tbody tr');
    expect(Array.from(first!.querySelectorAll('td')).slice(3).map(c => c.textContent?.trim())).toEqual(['n/a', 'n/a']);
  });

  const converted = { ...detailsFixture, reportingCurrency: 'USD', currencyRate: 1.3712, currencyRateDate: '2026-10-30',
    currencyRateSource: 'boc', displayCurrency: 'CAD' } as CompanyDetails;

  function currencyNote(details: CompanyDetails): string | undefined {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(details));
    fixture.detectChanges();
    return (fixture.nativeElement as HTMLElement).querySelector('.currency-note')?.textContent?.replace(/\s+/g, ' ').trim();
  }

  it('says when the figures were converted, at which month-end rate and from the Bank of Canada', () => {
    expect(currencyNote(converted))
      .toBe('Reported in USD; figures converted into CAD at 1.3712, the month-end rate of 2026-10-30 from the Bank of Canada.');
  });

  it('names the ECB when the rate came from the fallback', () => {
    expect(currencyNote({ ...converted, currencyRateSource: 'frankfurter-ecb' }))
      .toBe('Reported in USD; figures converted into CAD at 1.3712, the month-end rate of 2026-10-30 from the European Central Bank (via Frankfurter).');
  });

  it('says when no rate was found, so the figures stay in the reporting currency', () => {
    expect(currencyNote({ ...detailsFixture, reportingCurrency: 'GBP', fxMissing: true, displayCurrency: 'GBP' } as CompanyDetails))
      .toBe('Reported in GBP; no exchange rate into the currency of the price was found, so the figures are in GBP and the checks against the price are n/a.');
  });

  it('has no currency note when the figures were not converted', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(detailsFixture as CompanyDetails));

    fixture.detectChanges();

    expect((fixture.nativeElement as HTMLElement).querySelector('.currency-note')).toBeNull();
  });

  it('shows report dates as they are, not a day early in a western time zone', () => {
    // Report dates are midnight UTC.
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(detailsFixture as CompanyDetails));

    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('2025-12-31');
    expect(text).toContain('2026-06-30');
  });

  it('shows Yes and No for checks with data, and no n/a count', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(detailsFixture as CompanyDetails));

    fixture.detectChanges();

    const cells = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.data-table__data--score'))
      .map(cell => cell.textContent?.trim());
    expect(cells).toContain('Yes');
    expect(cells).toContain('No');
    expect(cells).not.toContain('n/a');
    expect((fixture.nativeElement as HTMLElement).querySelector('.na-count')).toBeNull();
    expect((fixture.nativeElement as HTMLElement).querySelector('.estimated')).toBeNull();
  });

  it('shows n/a for missing figures and checks, and the n/a count next to the score', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(missingDataFixture as CompanyDetails));

    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    const naCells = Array.from(root.querySelectorAll('.data-table__data--score.na'));
    expect(naCells).toHaveLength(7);
    expect(naCells.every(cell => cell.textContent?.trim() === 'n/a')).toBe(true);
    expect(root.querySelector('.na-count')?.textContent).toContain('(7 n/a)');
    expect(root.textContent).toContain('7 / 16');
    // e.g. Max Buy Price and Total Shareholders Equity
    const numericCells = Array.from(root.querySelectorAll('.data-table__data--numeric')).map(cell => cell.textContent?.trim());
    expect(numericCells.filter(text => text === 'n/a').length).toBeGreaterThanOrEqual(10);
    // Current retained earnings are estimated in this fixture; the oldest are missing.
    expect(Array.from(root.querySelectorAll('.estimated')).map(e => e.textContent?.trim())).toEqual(['(est.)']);
  });

  it('maps check results to labels and classes', () => {
    expect(component.checkLabel('Pass')).toBe('Yes');
    expect(component.checkLabel('Fail')).toBe('No');
    expect(component.checkLabel('NotAvailable')).toBe('n/a');
    expect(component.checkClass('Fail')).toEqual({ no: true, na: false });
    expect(component.checkClass('NotAvailable')).toEqual({ no: false, na: true });
  });

  // T8c: the ordinary checks' tooltips from the core's thresholds; rows hidden unless the ordinary scorecard is the score

  it('takes each ordinary check\'s tooltip from the core\'s threshold', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(detailsFixture as CompanyDetails));
    fixture.detectChanges();

    expect(component.ordinaryTooltip(1)).toBe('Is debt-to-equity < 0.5? Debt is long-term debt plus debt due within a year.');
    expect(component.ordinaryTooltip(2)).toBe('Is book value > 187.5 million CAD? The floor is 150 million US dollars, in the currency of the price.');
    expect(component.ordinaryTooltip(6)).toContain('≥ 8%');
    expect(component.ordinaryTooltip(8)).toContain('< 40%');
    expect(component.ordinaryTooltip(12)).toBe('Have there been ≥ 4 years of annual reports?');
    expect(component.ordinaryTooltip(14)).toContain('≥ 10%');
    expect(component.ordinaryTooltip(14)).toContain('net cash flow plus dividends');
    expect(component.ordinaryTooltip(15)).toContain('≥ 10%');
    expect(component.ordinaryTooltip(16)).toContain('≥ 4 of 5 years ≥ 10%');
    const tooltips = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.ordinary-check-row span'))
      .map(span => (span as unknown as { matTooltip?: string }).matTooltip);
    expect(tooltips).toContain(component.ordinaryTooltip(2));
    expect(tooltips.join(' ')).not.toContain('$150 million');
    expect((fixture.nativeElement as HTMLElement).querySelectorAll('.ordinary-check-row')).toHaveLength(4);
  });

  it('shows rebuilding instead of a score for a company not scored yet', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of({ ...detailsFixture, scoringState: 'Rebuilding', ordinaryCheckThresholds: null,
      overallScore: 0, notAvailableCount: 16 } as CompanyDetails));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.ordinary-not-scored')?.textContent?.trim()).toBe('Not scored yet: this company\'s figures are being rebuilt.');
    expect(root.querySelector('.overall-score')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('rebuilding');
    expect(root.querySelectorAll('.ordinary-check-row')).toHaveLength(0);
  });

  it('shows failed instead of a score for a company the core refused', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of({ ...detailsFixture, scoringState: 'Failed', ordinaryCheckThresholds: null,
      overallScore: 0, notAvailableCount: 16 } as CompanyDetails));
    fixture.detectChanges();

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.ordinary-not-scored')?.textContent?.trim()).toBe('Not scored: the scoring core refused this company\'s data.');
    expect(root.querySelector('.overall-score')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('failed');
  });

  it('shows the score of an ordinary company with its n/a count', () => {
    companyServiceSpy.getCompanyDetails.mockReturnValue(of(missingDataFixture as CompanyDetails));
    fixture.detectChanges();

    const score = (fixture.nativeElement as HTMLElement).querySelector('.overall-score');
    expect(score?.querySelector('strong')?.textContent?.trim()).toBe('7 / 16');
    expect(score?.querySelector('.na-count')?.textContent?.trim()).toBe('(7 n/a)'); // spaced by its margin
  });
});
