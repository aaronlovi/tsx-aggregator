import { CompanySummary } from './company.summary';

describe('CompanySummary', () => {
  const base = {
    exchange: 'TSX', instrumentSymbol: 'X', companyName: 'X Corp', pricePerShare: 10, overallScore: 16, scoringState: 'Scored',
    estimatedNextYearTotalReturnPercentage_FromCashFlow: 13, estimatedNextYearTotalReturnPercentage_FromOwnerEarnings: 11,
    returnOnEquity_FromCashFlow: 0.014, returnOnEquity_FromOwnerEarnings: 0.016,
  };

  it('shows the ordinary est. returns and ROE for an ordinary company', () => {
    const row = new CompanySummary({ ...base, scorecard: 'Ordinary' });

    expect(row.isFinancial).toBe(false);
    expect(row.shownReturnFromCashFlow).toBe(13);
    expect(row.shownReturnFromOwnerEarnings).toBe(11);
    expect(row.shownRoeFromCashFlow).toBe(0.014);
    expect(row.shownRoeFromOwnerEarnings).toBe(0.016);
  });

  it("shows a financial company's own yields and ROE in the same columns", () => {
    const row = new CompanySummary({
      ...base, scorecard: 'Investment', estimatedNextYearTotalReturnPercentage_FromCashFlow: null,
      estimatedNextYearTotalReturnPercentage_FromOwnerEarnings: null,
      financialEarningsYieldPct: 17.8, financialLowerEarningsYieldPct: 17.6, financialRoeNetIncome: 0.173, financialRoeEconomic: 0.171,
    });

    expect(row.isFinancial).toBe(true);
    expect(row.shownReturnFromCashFlow).toBe(17.8);
    expect(row.shownReturnFromOwnerEarnings).toBe(17.6);
    expect(row.shownRoeFromCashFlow).toBe(0.173);
    expect(row.shownRoeFromOwnerEarnings).toBe(0.171);
  });

  it('shows n/a, not the ordinary figures, when a financial figure is missing', () => {
    const row = new CompanySummary({ ...base, scorecard: 'Bank' });

    expect(row.shownReturnFromCashFlow).toBeNull();
    expect(row.shownRoeFromCashFlow).toBeNull();
  });

  it('is not financial without a scorecard (not scored, or an older API)', () => {
    const row = new CompanySummary({ ...base });

    expect(row.scorecard).toBeNull();
    expect(row.isFinancial).toBe(false);
    expect(row.shownRoeFromCashFlow).toBe(0.014);
  });
});
