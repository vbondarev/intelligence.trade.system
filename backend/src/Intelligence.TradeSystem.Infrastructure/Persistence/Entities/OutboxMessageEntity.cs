namespace Intelligence.TradeSystem.Infrastructure.Persistence.Entities;

public sealed class OutboxMessageEntity
{
    public Guid EventId { get; set; }
    public string EventType { get; set; } = null!;
    public int SchemaVersion { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string Payload { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public string? ClaimedBy { get; set; }
    public Guid? ClaimToken { get; set; }
    public DateTimeOffset? ClaimExpiresAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public DateTimeOffset? TerminalFailedAt { get; set; }
    public DateTimeOffset? LastFailureAt { get; set; }
    public OutboxFailureCategory? LastFailureCategory { get; set; }
    public int DeliveryGeneration { get; set; }
    public Guid? LifecycleUserId { get; set; }
    public Guid? LifecyclePositionId { get; set; }
    public int? LifecycleSequence { get; set; }
    public bool LifecycleGap { get; set; }

    public OutboxLifecycleKey? LifecycleKey =>
        LifecycleUserId is { } userId && LifecyclePositionId is { } positionId && LifecycleSequence is { } sequence
            ? new(userId, positionId, sequence)
            : null;
}
