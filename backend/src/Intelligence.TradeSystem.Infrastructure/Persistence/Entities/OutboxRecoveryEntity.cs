namespace Intelligence.TradeSystem.Infrastructure.Persistence.Entities;

public sealed class OutboxRecoveryEntity
{
    public Guid OperationId { get; set; }
    public Guid EventId { get; set; }
    public Guid UserId { get; set; }
    public int PreviousGeneration { get; set; }
    public int PreviousAttemptCount { get; set; }
    public DateTimeOffset PreviousTerminalFailedAt { get; set; }
    public DateTimeOffset? PreviousLastFailureAt { get; set; }
    public OutboxFailureCategory? PreviousFailureCategory { get; set; }
    public string DatabasePrincipal { get; set; } = null!;
    public DateTimeOffset RecoveredAt { get; set; }
}
