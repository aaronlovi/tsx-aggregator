using System.Text.Json.Serialization;

namespace tsx_aggregator.models;

/// <summary>
/// The outcome of one scoring check (W1). NotAvailable means an input was missing from the source data; it earns no
/// point, like Fail, but the UI and the alert can tell the two apart. Serialized as a string ("Pass", "Fail",
/// "NotAvailable").
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CheckResult>))]
public enum CheckResult {
    Pass,
    Fail,
    NotAvailable,
}

/// <summary>The shared core's check outcomes as tsx's <see cref="CheckResult"/>.</summary>
public static class CheckResults {
    public static CheckResult From(InnoAndLogic.Scoring.Rules.Common.CheckOutcome outcome) => outcome switch {
        InnoAndLogic.Scoring.Rules.Common.CheckOutcome.Pass => CheckResult.Pass,
        InnoAndLogic.Scoring.Rules.Common.CheckOutcome.Fail => CheckResult.Fail,
        InnoAndLogic.Scoring.Rules.Common.CheckOutcome.NotAvailable => CheckResult.NotAvailable,
        _ => throw new System.ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown check outcome."),
    };
}
