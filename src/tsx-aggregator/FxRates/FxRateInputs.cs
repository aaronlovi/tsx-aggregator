using System;
using System.Threading;
using tsx_aggregator.Services;

namespace tsx_aggregator.FxRates;

public abstract class FxRateInputBase : ServiceInputBase {
    protected FxRateInputBase(long reqId, CancellationTokenSource? cancellationTokenSource)
        : base(reqId, cancellationTokenSource) { }
}

/// <summary>The interval elapsed: fetch the recent rates unless paused.</summary>
public sealed class FxRateTimeoutInput : FxRateInputBase {
    public FxRateTimeoutInput(long reqId) : base(reqId, null) { }
}

public sealed class FxRatePauseServiceInput : FxRateInputBase {
    public FxRatePauseServiceInput(long reqId, bool pauseNotResume, CancellationTokenSource? cts)
        : base(reqId, cts) => PauseNotResume = pauseNotResume;

    public bool PauseNotResume { get; init; }

    public override string ToString() => $"FxRatePauseServiceInput {ReqId} pause={PauseNotResume}";
}
