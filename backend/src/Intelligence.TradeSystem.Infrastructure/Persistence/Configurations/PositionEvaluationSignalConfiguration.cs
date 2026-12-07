using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Configurations;

internal sealed class PositionEvaluationSignalConfiguration : IEntityTypeConfiguration<PositionEvaluationSignalEntity>
{
    public void Configure(EntityTypeBuilder<PositionEvaluationSignalEntity> builder)
    {
        builder.ToTable("position_evaluation_signals");
        builder.HasKey(x => x.PositionId);
        builder.Property(x => x.PositionId).HasColumnName("position_id").ValueGeneratedNever();
        builder.Property(x => x.LifecycleSeen).HasColumnName("lifecycle_seen");
        builder.Property(x => x.LifecycleAttempted).HasColumnName("lifecycle_attempted");
        builder.Property(x => x.LifecycleRequestedAt).HasColumnName("lifecycle_requested_at");
        builder.Property(x => x.PortfolioAttemptedAt).HasColumnName("portfolio_attempted_at");
        builder.Property(x => x.PortfolioAttemptedId).HasColumnName("portfolio_attempted_id");
        builder.Property(x => x.PortfolioTransitionAt).HasColumnName("portfolio_transition_at");
        builder.Property(x => x.PortfolioTransitionId).HasColumnName("portfolio_transition_id");
        builder.Property(x => x.PortfolioRequestedAt).HasColumnName("portfolio_requested_at");
        builder.Property(x => x.RecommendationId).HasColumnName("recommendation_id");
        builder.Property(x => x.RecommendationDueAt).HasColumnName("recommendation_due_at");
        builder.ComplexProperty(x => x.Liquidation, episode => ConfigureEpisode(episode, "liquidation"));
        builder.ComplexProperty(x => x.AdverseMove, episode => ConfigureEpisode(episode, "adverse_move"));
        builder.Property(x => x.RequestedAt).HasColumnName("requested_at").HasComputedColumnSql(
            "LEAST(lifecycle_requested_at, portfolio_requested_at, liquidation_requested_at, adverse_move_requested_at)",
            stored: true);
        builder.HasIndex(x => new { x.RequestedAt, x.PositionId })
            .HasFilter("requested_at IS NOT NULL")
            .HasDatabaseName("ix_position_evaluation_signals_requested");
        builder.HasOne<PositionEvaluationScheduleEntity>().WithOne()
            .HasForeignKey<PositionEvaluationSignalEntity>(x => x.PositionId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_position_evaluation_signals_schedule");
    }

    private static void ConfigureEpisode(
        ComplexPropertyBuilder<PositionEvaluationMarketEpisode> episode, string prefix)
    {
        episode.IsRequired();
        episode.Property(x => x.ObservedAt).HasColumnName(prefix + "_observed_at");
        episode.Property(x => x.EnteredAt).HasColumnName(prefix + "_entered_at");
        episode.Property(x => x.Attempted).HasColumnName(prefix + "_attempted");
        episode.Property(x => x.RequestedAt).HasColumnName(prefix + "_requested_at");
    }
}

internal sealed class PositionEvaluationPortfolioWorkConfiguration
    : IEntityTypeConfiguration<PositionEvaluationPortfolioWorkEntity>
{
    public void Configure(EntityTypeBuilder<PositionEvaluationPortfolioWorkEntity> builder)
    {
        builder.ToTable("position_evaluation_portfolio_work");
        builder.HasKey(x => x.ExchangeAccountId);
        builder.Property(x => x.ExchangeAccountId).HasColumnName("exchange_account_id").ValueGeneratedNever();
        builder.Property(x => x.DirtyVersion).HasColumnName("dirty_version");
        builder.Property(x => x.HandledVersion).HasColumnName("handled_version");
        builder.Property(x => x.ReadingVersion).HasColumnName("reading_version");
        builder.Property(x => x.LastServedAt).HasColumnName("last_served_at");
        builder.Property(x => x.UpperAt).HasColumnName("upper_at");
        builder.Property(x => x.UpperId).HasColumnName("upper_id");
        builder.Property(x => x.CheckpointAt).HasColumnName("checkpoint_at");
        builder.Property(x => x.CheckpointId).HasColumnName("checkpoint_id");
        builder.Property(x => x.CheckpointDecision).HasColumnName("checkpoint_decision").HasConversion<string>();
        builder.Property(x => x.TransitionAt).HasColumnName("transition_at");
        builder.Property(x => x.TransitionId).HasColumnName("transition_id");
        builder.Property(x => x.PositionCursor).HasColumnName("position_cursor");
        builder.HasOne<ExchangeAccountEntity>().WithOne()
            .HasForeignKey<PositionEvaluationPortfolioWorkEntity>(x => x.ExchangeAccountId)
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_position_evaluation_portfolio_work_account");
        builder.HasIndex(x => new { x.LastServedAt, x.ExchangeAccountId })
            .HasFilter("dirty_version <> handled_version")
            .HasDatabaseName("ix_position_evaluation_portfolio_work_due");
    }
}
