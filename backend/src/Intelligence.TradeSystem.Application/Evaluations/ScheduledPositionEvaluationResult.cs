namespace Intelligence.TradeSystem.Application.Evaluations;

public enum ScheduledPositionEvaluationOutcome
{
    Succeeded,
    Deferred,
    Excluded,
    Failed,
}

public enum ScheduledPositionEvaluationFailure
{
    MarketUnavailable,
    ConcurrencyConflict,
    LeaseLost,
}

public sealed record ScheduledPositionEvaluationResult(
    ScheduledPositionEvaluationOutcome Outcome,
    PositionEvaluationNotEvaluableReason? NotEvaluableReason = null,
    ScheduledPositionEvaluationFailure? Failure = null);
