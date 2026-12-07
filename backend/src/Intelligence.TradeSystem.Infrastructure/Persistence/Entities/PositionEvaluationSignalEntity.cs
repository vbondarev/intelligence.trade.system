namespace Intelligence.TradeSystem.Infrastructure.Persistence.Entities;

internal sealed class PositionEvaluationSignalEntity
{
    public Guid PositionId { get; set; }
    public int LifecycleSeen { get; set; }
    public int LifecycleAttempted { get; set; }
    public DateTimeOffset? LifecycleRequestedAt { get; set; }
    public DateTimeOffset? PortfolioAttemptedAt { get; set; }
    public long? PortfolioAttemptedId { get; set; }
    public DateTimeOffset? PortfolioTransitionAt { get; set; }
    public long? PortfolioTransitionId { get; set; }
    public DateTimeOffset? PortfolioRequestedAt { get; set; }
    public Guid? RecommendationId { get; set; }
    public DateTimeOffset? RecommendationDueAt { get; set; }
    public PositionEvaluationMarketEpisode Liquidation { get; set; } = new();
    public PositionEvaluationMarketEpisode AdverseMove { get; set; } = new();
    public DateTimeOffset? RequestedAt { get; private set; }
}

internal sealed class PositionEvaluationMarketEpisode
{
    public DateTimeOffset? ObservedAt { get; set; }
    public DateTimeOffset? EnteredAt { get; set; }
    public bool Attempted { get; set; }
    public DateTimeOffset? RequestedAt { get; set; }

    internal void Observe(bool? inside, DateTimeOffset observationTime, DateTimeOffset now)
    {
        if (inside is null || observationTime <= ObservedAt)
            return;

        ObservedAt = observationTime;
        if (inside == false)
        {
            EnteredAt = null;
            RequestedAt = null;
            Attempted = false;
            return;
        }

        EnteredAt ??= observationTime;
        if (!Attempted)
            RequestedAt ??= now;
    }

    internal bool IsApplicable(bool? inside) => RequestedAt.HasValue && inside == true;

    internal void Start(bool? inside)
    {
        if (IsApplicable(inside))
            Attempted = true;

        RequestedAt = null;
    }
}
