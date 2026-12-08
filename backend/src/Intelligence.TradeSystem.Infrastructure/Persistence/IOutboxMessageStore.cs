namespace Intelligence.TradeSystem.Infrastructure.Persistence;

public enum OutboxFailureCategory
{
    ContractInvalid,
    NoHandlers,
    HandlerFailed,
    HandlerTimeout,
    BudgetExhausted,
}

public enum OutboxDeliveryOutcome
{
    ClaimLost,
    Processed,
    RetryScheduled,
    TerminalFailure,
}

public interface IOutboxMessageStore
{
    Task<IReadOnlyList<OutboxMessageClaim>> ClaimAsync(
        int batchSize, string claimedBy, TimeSpan claimDuration, CancellationToken cancellationToken = default);

    Task<TimeSpan> GetRemainingLeaseAsync(OutboxMessageClaim claim, CancellationToken cancellationToken = default);

    Task<OutboxDeliveryOutcome> FinishAsync(
        OutboxMessageClaim claim, OutboxFailureCategory? failureCategory, int maxAttempts,
        TimeSpan retryDelay, CancellationToken cancellationToken = default);

    Task<string> ReadOutcomeAsync(OutboxMessageClaim claim, CancellationToken cancellationToken = default);

    Task<OutboxStateCounts> ReadStateCountsAsync(CancellationToken cancellationToken = default);
}

public sealed record OutboxStateCounts(int Terminal, int Held, int ExpiredLeases);
