using System;
using System.Collections.Generic;
using InnoAndLogic.Scoring.Rules.Aggregation;
using InnoAndLogic.Scoring.Rules.Common;
using InnoAndLogic.Scoring.Rules.Evaluation;
using InnoAndLogic.Scoring.Rules.Input;
using tsx_aggregator.Services;
using tsx_aggregator.shared;
using CoreCheckResult = InnoAndLogic.Scoring.Rules.Evaluation.CheckResult;
using CoreFinancialGroup = InnoAndLogic.Scoring.Rules.Common.FinancialGroup;

namespace tsx_aggregator.models;

/// <summary>
/// The shared core's <see cref="ScoreResult"/> to and from its gRPC message, <see cref="ScoreResultMsg"/> (Shared Scoring
/// LLD 14.1, T7): tsx-aggregator evaluates and sends it; the web API and the alert read it back. Every field maps; a null
/// figure is an unset field, a null date an empty string. Amounts keep the 9 decimal places of <see cref="DecimalValue"/>.
/// </summary>
public static class ScoreResultMessages {
    public static ScoreResultMsg ToMessage(ScoreResult result) {
        ArgumentNullException.ThrowIfNull(result);
        var message = new ScoreResultMsg {
            Scorecard = ToMessage(result.Scorecard),
            Score = result.Score,
            ComputableChecks = result.ComputableChecks,
            NotAvailableChecks = result.NotAvailableChecks,
            MarketCap = DecimalValue.FromNullable(result.MarketCap),
            DebtToEquity = DecimalValue.FromNullable(result.DebtToEquity),
            PriceToBook = DecimalValue.FromNullable(result.PriceToBook),
            DebtToBook = DecimalValue.FromNullable(result.DebtToBook),
            EstimatedReturnCashFlow = DecimalValue.FromNullable(result.EstimatedReturnCashFlow),
            EstimatedReturnOwnerEarnings = DecimalValue.FromNullable(result.EstimatedReturnOwnerEarnings),
            MaxPrice = DecimalValue.FromNullable(result.MaxPrice),
            PercentageUpside = DecimalValue.FromNullable(result.PercentageUpside),
            IsStale = result.IsStale,
            FxMissing = result.FxMissing,
            ReportingToPriceUsed = ToMessage(result.ReportingToPriceUsed),
            UsdToPriceUsed = ToMessage(result.UsdToPriceUsed),
            DisplayFigures = ToMessage(result.DisplayFigures),
            DisplayCurrency = result.DisplayCurrency,
        };
        foreach (CoreCheckResult check in result.Checks) {
            message.Checks.Add(new CheckResultMsg {
                Number = check.Number,
                Name = check.Name,
                Figure = DecimalValue.FromNullable(check.Figure),
                Threshold = check.Threshold,
                Outcome = ToMessage(check.Outcome),
            });
        }
        return message;
    }

    /// <exception cref="FormatException">A date is not yyyy-MM-dd, or a required field is unset.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An enum is unspecified or unknown.</exception>
    public static ScoreResult ToScoreResult(ScoreResultMsg message) {
        ArgumentNullException.ThrowIfNull(message);
        var checks = new List<CoreCheckResult>(message.Checks.Count);
        foreach (CheckResultMsg check in message.Checks)
            checks.Add(new CoreCheckResult(check.Number, check.Name, DecimalValue.ToNullable(check.Figure), check.Threshold, ToOutcome(check.Outcome)));

        return new ScoreResult(
            Scorecard: ToScorecard(message.Scorecard),
            Checks: checks,
            Score: message.Score,
            ComputableChecks: message.ComputableChecks,
            NotAvailableChecks: message.NotAvailableChecks,
            MarketCap: DecimalValue.ToNullable(message.MarketCap),
            DebtToEquity: DecimalValue.ToNullable(message.DebtToEquity),
            PriceToBook: DecimalValue.ToNullable(message.PriceToBook),
            DebtToBook: DecimalValue.ToNullable(message.DebtToBook),
            EstimatedReturnCashFlow: DecimalValue.ToNullable(message.EstimatedReturnCashFlow),
            EstimatedReturnOwnerEarnings: DecimalValue.ToNullable(message.EstimatedReturnOwnerEarnings),
            MaxPrice: DecimalValue.ToNullable(message.MaxPrice),
            PercentageUpside: DecimalValue.ToNullable(message.PercentageUpside),
            IsStale: message.IsStale,
            FxMissing: message.FxMissing,
            ReportingToPriceUsed: ToFxConversion(message.ReportingToPriceUsed),
            UsdToPriceUsed: ToFxConversion(message.UsdToPriceUsed),
            DisplayFigures: ToCompanyFigures(message.DisplayFigures ?? throw Unset(nameof(message.DisplayFigures))),
            DisplayCurrency: message.DisplayCurrency);
    }

    // ---- Figures ----

    private static CompanyFiguresMsg ToMessage(CompanyFigures figures) {
        var message = new CompanyFiguresMsg {
            Version = figures.Version,
            ReportingCurrency = figures.ReportingCurrency,
            Group = ToMessage(figures.Group),
            NewestReportDate = ToMessageDate(figures.NewestReportDate),
            HistoryYears = figures.HistoryYears,
            NewestYearEnd = ToMessageDate(figures.NewestYearEnd),
            LatestBalanceSheetDate = Utilities.ToIsoDate(figures.LatestBalanceSheetDate),
            Equity = DecimalValue.FromNullable(figures.Equity),
            Goodwill = figures.Goodwill,
            Intangibles = figures.Intangibles,
            BookValue = DecimalValue.FromNullable(figures.BookValue),
            LongTermDebt = figures.LongTermDebt,
            CurrentDebt = figures.CurrentDebt,
            TotalDebt = figures.TotalDebt,
            LatestDividendsPaid = DecimalValue.FromNullable(figures.LatestDividendsPaid),
            AverageNetCashFlow = DecimalValue.FromNullable(figures.AverageNetCashFlow),
            AverageDividends = DecimalValue.FromNullable(figures.AverageDividends),
            AverageOwnerEarnings = DecimalValue.FromNullable(figures.AverageOwnerEarnings),
            LatestOwnerEarnings = DecimalValue.FromNullable(figures.LatestOwnerEarnings),
            LatestNetCashFlow = DecimalValue.FromNullable(figures.LatestNetCashFlow),
            NetCashFlowYears = figures.NetCashFlowYears,
            OwnerEarningsYears = figures.OwnerEarningsYears,
            RoeCashFlow = ToMessage(figures.RoeCashFlow),
            RoeOwnerEarnings = ToMessage(figures.RoeOwnerEarnings),
            AdjustedRetainedEarnings = DecimalValue.FromNullable(figures.AdjustedRetainedEarnings),
            OldestRetainedEarnings = DecimalValue.FromNullable(figures.OldestRetainedEarnings),
            CurrentRetainedEarningsEstimated = figures.CurrentRetainedEarningsEstimated,
            OldestRetainedEarningsEstimated = figures.OldestRetainedEarningsEstimated,
            Financial = figures.Financial is FinancialFigures financial ? ToMessage(financial) : null,
        };
        foreach (YearFigures year in figures.Years) {
            message.Years.Add(new YearFiguresMsg {
                YearEnd = Utilities.ToIsoDate(year.YearEnd),
                NetCashFlow = DecimalValue.FromNullable(year.NetCashFlow),
                OwnerEarnings = DecimalValue.FromNullable(year.OwnerEarnings),
                CapexPurchases = DecimalValue.FromNullable(year.CapexPurchases),
                Capex = DecimalValue.FromNullable(year.Capex),
            });
        }
        return message;
    }

    private static CompanyFigures ToCompanyFigures(CompanyFiguresMsg message) {
        var years = new List<YearFigures>(message.Years.Count);
        foreach (YearFiguresMsg year in message.Years) {
            years.Add(new YearFigures(ToDate(year.YearEnd), DecimalValue.ToNullable(year.NetCashFlow), DecimalValue.ToNullable(year.OwnerEarnings),
                DecimalValue.ToNullable(year.CapexPurchases), DecimalValue.ToNullable(year.Capex)));
        }

        return new CompanyFigures {
            Version = message.Version,
            ReportingCurrency = message.ReportingCurrency,
            Group = ToGroup(message.Group),
            NewestReportDate = ToNullableDate(message.NewestReportDate),
            HistoryYears = message.HistoryYears,
            NewestYearEnd = ToNullableDate(message.NewestYearEnd),
            LatestBalanceSheetDate = ToDate(message.LatestBalanceSheetDate),
            Equity = DecimalValue.ToNullable(message.Equity),
            Goodwill = ToDecimal(message.Goodwill, nameof(message.Goodwill)),
            Intangibles = ToDecimal(message.Intangibles, nameof(message.Intangibles)),
            BookValue = DecimalValue.ToNullable(message.BookValue),
            LongTermDebt = ToDecimal(message.LongTermDebt, nameof(message.LongTermDebt)),
            CurrentDebt = ToDecimal(message.CurrentDebt, nameof(message.CurrentDebt)),
            TotalDebt = ToDecimal(message.TotalDebt, nameof(message.TotalDebt)),
            LatestDividendsPaid = DecimalValue.ToNullable(message.LatestDividendsPaid),
            AverageNetCashFlow = DecimalValue.ToNullable(message.AverageNetCashFlow),
            AverageDividends = DecimalValue.ToNullable(message.AverageDividends),
            AverageOwnerEarnings = DecimalValue.ToNullable(message.AverageOwnerEarnings),
            LatestOwnerEarnings = DecimalValue.ToNullable(message.LatestOwnerEarnings),
            LatestNetCashFlow = DecimalValue.ToNullable(message.LatestNetCashFlow),
            NetCashFlowYears = message.NetCashFlowYears,
            OwnerEarningsYears = message.OwnerEarningsYears,
            RoeCashFlow = ToRoeResult(message.RoeCashFlow, nameof(message.RoeCashFlow)),
            RoeOwnerEarnings = ToRoeResult(message.RoeOwnerEarnings, nameof(message.RoeOwnerEarnings)),
            AdjustedRetainedEarnings = DecimalValue.ToNullable(message.AdjustedRetainedEarnings),
            OldestRetainedEarnings = DecimalValue.ToNullable(message.OldestRetainedEarnings),
            CurrentRetainedEarningsEstimated = message.CurrentRetainedEarningsEstimated,
            OldestRetainedEarningsEstimated = message.OldestRetainedEarningsEstimated,
            Financial = message.Financial is FinancialFiguresMsg financial ? ToFinancialFigures(financial) : null,
            Years = years,
        };
    }

    private static FinancialFiguresMsg ToMessage(FinancialFigures financial) {
        var message = new FinancialFiguresMsg {
            AverageNetIncome = DecimalValue.FromNullable(financial.AverageNetIncome),
            AverageEconomicEarnings = DecimalValue.FromNullable(financial.AverageEconomicEarnings),
            AverageCommonDividends = DecimalValue.FromNullable(financial.AverageCommonDividends),
            LatestNetIncome = DecimalValue.FromNullable(financial.LatestNetIncome),
            LowerEarnings = DecimalValue.FromNullable(financial.LowerEarnings),
            RoeNetIncome = ToMessage(financial.RoeNetIncome),
            RoeEconomic = ToMessage(financial.RoeEconomic),
            BookMultiple = DecimalValue.FromNullable(financial.BookMultiple),
            Payout = DecimalValue.FromNullable(financial.Payout),
            Quality = DecimalValue.FromNullable(financial.Quality),
            QualityYears = financial.QualityYears,
            QualityDenominatorNonPositive = financial.QualityDenominatorNonPositive,
            Growth = DecimalValue.FromNullable(financial.Growth),
            GrowthYears = financial.GrowthYears,
            ConsistencyYears = financial.ConsistencyYears,
            ConsistencyPassingYears = financial.ConsistencyPassingYears,
            EquityToAssetsPct = DecimalValue.FromNullable(financial.EquityToAssetsPct),
            NetAssetsNonPositive = financial.NetAssetsNonPositive,
            TangibleCommonEquity = DecimalValue.FromNullable(financial.TangibleCommonEquity),
        };
        foreach (FinancialYearFigures year in financial.Years) {
            message.Years.Add(new FinancialYearFiguresMsg {
                YearEnd = Utilities.ToIsoDate(year.YearEnd),
                NetIncome = DecimalValue.FromNullable(year.NetIncome),
                EconomicEarnings = DecimalValue.FromNullable(year.EconomicEarnings),
                AverageCommonEquity = DecimalValue.FromNullable(year.AverageCommonEquity),
            });
        }
        return message;
    }

    private static FinancialFigures ToFinancialFigures(FinancialFiguresMsg message) {
        var years = new List<FinancialYearFigures>(message.Years.Count);
        foreach (FinancialYearFiguresMsg year in message.Years) {
            years.Add(new FinancialYearFigures(ToDate(year.YearEnd), DecimalValue.ToNullable(year.NetIncome),
                DecimalValue.ToNullable(year.EconomicEarnings), DecimalValue.ToNullable(year.AverageCommonEquity)));
        }

        return new FinancialFigures {
            AverageNetIncome = DecimalValue.ToNullable(message.AverageNetIncome),
            AverageEconomicEarnings = DecimalValue.ToNullable(message.AverageEconomicEarnings),
            AverageCommonDividends = DecimalValue.ToNullable(message.AverageCommonDividends),
            LatestNetIncome = DecimalValue.ToNullable(message.LatestNetIncome),
            LowerEarnings = DecimalValue.ToNullable(message.LowerEarnings),
            RoeNetIncome = ToRoeResult(message.RoeNetIncome, nameof(message.RoeNetIncome)),
            RoeEconomic = ToRoeResult(message.RoeEconomic, nameof(message.RoeEconomic)),
            BookMultiple = DecimalValue.ToNullable(message.BookMultiple),
            Payout = DecimalValue.ToNullable(message.Payout),
            Quality = DecimalValue.ToNullable(message.Quality),
            QualityYears = message.QualityYears,
            QualityDenominatorNonPositive = message.QualityDenominatorNonPositive,
            Growth = DecimalValue.ToNullable(message.Growth),
            GrowthYears = message.GrowthYears,
            ConsistencyYears = message.ConsistencyYears,
            ConsistencyPassingYears = message.ConsistencyPassingYears,
            EquityToAssetsPct = DecimalValue.ToNullable(message.EquityToAssetsPct),
            NetAssetsNonPositive = message.NetAssetsNonPositive,
            TangibleCommonEquity = DecimalValue.ToNullable(message.TangibleCommonEquity),
            Years = years,
        };
    }

    private static RoeResultMsg ToMessage(RoeResult roe) {
        var message = new RoeResultMsg {
            Value = DecimalValue.FromNullable(roe.Value),
            SignFail = roe.SignFail,
            EnteringYears = roe.EnteringYears,
            SumNumerator = roe.SumNumerator,
            SumAverageEquity = roe.SumAverageEquity,
        };
        foreach (RoeYear year in roe.Years) {
            message.Years.Add(new RoeYearMsg {
                YearEnd = Utilities.ToIsoDate(year.YearEnd),
                Numerator = year.Numerator,
                AverageEquity = year.AverageEquity,
                Pct = DecimalValue.FromNullable(year.Pct),
            });
        }
        return message;
    }

    private static RoeResult ToRoeResult(RoeResultMsg? message, string field) {
        if (message is null)
            throw Unset(field);
        var years = new List<RoeYear>(message.Years.Count);
        foreach (RoeYearMsg year in message.Years) {
            years.Add(new RoeYear(ToDate(year.YearEnd), ToDecimal(year.Numerator, nameof(year.Numerator)),
                ToDecimal(year.AverageEquity, nameof(year.AverageEquity)), DecimalValue.ToNullable(year.Pct)));
        }
        return new RoeResult(DecimalValue.ToNullable(message.Value), message.SignFail, message.EnteringYears,
            ToDecimal(message.SumNumerator, nameof(message.SumNumerator)), ToDecimal(message.SumAverageEquity, nameof(message.SumAverageEquity)),
            years);
    }

    private static FxConversionMsg? ToMessage(FxConversion? conversion) => conversion is null ? null : new FxConversionMsg {
        Rate = conversion.Rate,
        RateDate = Utilities.ToIsoDate(conversion.RateDate),
        Source = conversion.Source,
    };

    private static FxConversion? ToFxConversion(FxConversionMsg? message) => message is null
        ? null
        : new FxConversion(ToDecimal(message.Rate, nameof(message.Rate)), ToDate(message.RateDate), message.Source);

    // ---- Enums: an unspecified value (an older or broken sender) is refused ----

    private static ScorecardMsg ToMessage(Scorecard scorecard) => scorecard switch {
        Scorecard.Ordinary => ScorecardMsg.Ordinary,
        Scorecard.Bank => ScorecardMsg.Bank,
        Scorecard.Lender => ScorecardMsg.Lender,
        Scorecard.Insurer => ScorecardMsg.Insurer,
        Scorecard.Investment => ScorecardMsg.Investment,
        _ => throw new ArgumentOutOfRangeException(nameof(scorecard), scorecard, "Unknown scorecard."),
    };

    private static Scorecard ToScorecard(ScorecardMsg scorecard) => scorecard switch {
        ScorecardMsg.Ordinary => Scorecard.Ordinary,
        ScorecardMsg.Bank => Scorecard.Bank,
        ScorecardMsg.Lender => Scorecard.Lender,
        ScorecardMsg.Insurer => Scorecard.Insurer,
        ScorecardMsg.Investment => Scorecard.Investment,
        _ => throw new ArgumentOutOfRangeException(nameof(scorecard), scorecard, "Unknown scorecard."),
    };

    private static CheckOutcomeMsg ToMessage(CheckOutcome outcome) => outcome switch {
        CheckOutcome.Pass => CheckOutcomeMsg.Pass,
        CheckOutcome.Fail => CheckOutcomeMsg.Fail,
        CheckOutcome.NotAvailable => CheckOutcomeMsg.NotAvailable,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown check outcome."),
    };

    private static CheckOutcome ToOutcome(CheckOutcomeMsg outcome) => outcome switch {
        CheckOutcomeMsg.Pass => CheckOutcome.Pass,
        CheckOutcomeMsg.Fail => CheckOutcome.Fail,
        CheckOutcomeMsg.NotAvailable => CheckOutcome.NotAvailable,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown check outcome."),
    };

    private static FinancialGroupMsg ToMessage(CoreFinancialGroup group) => group switch {
        CoreFinancialGroup.None => FinancialGroupMsg.None,
        CoreFinancialGroup.Bank => FinancialGroupMsg.Bank,
        CoreFinancialGroup.Lender => FinancialGroupMsg.Lender,
        CoreFinancialGroup.Insurer => FinancialGroupMsg.Insurer,
        CoreFinancialGroup.Investment => FinancialGroupMsg.Investment,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "Unknown financial group."),
    };

    private static CoreFinancialGroup ToGroup(FinancialGroupMsg group) => group switch {
        FinancialGroupMsg.None => CoreFinancialGroup.None,
        FinancialGroupMsg.Bank => CoreFinancialGroup.Bank,
        FinancialGroupMsg.Lender => CoreFinancialGroup.Lender,
        FinancialGroupMsg.Insurer => CoreFinancialGroup.Insurer,
        FinancialGroupMsg.Investment => CoreFinancialGroup.Investment,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "Unknown financial group."),
    };

    // ---- Scalars ----

    private static decimal ToDecimal(DecimalValue? value, string field) => value is null ? throw Unset(field) : value;

    private static string ToMessageDate(DateOnly? date) => date is DateOnly d ? Utilities.ToIsoDate(d) : "";

    private static DateOnly? ToNullableDate(string text) => text.Length == 0 ? null : ToDate(text);

    private static DateOnly ToDate(string text) =>
        Utilities.TryParseIsoDate(text, out DateOnly date) ? date : throw new FormatException($"'{text}' is not a yyyy-MM-dd date");

    private static FormatException Unset(string field) => new($"{field} is unset");
}
