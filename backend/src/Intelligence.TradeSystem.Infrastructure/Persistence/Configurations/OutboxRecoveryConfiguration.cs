using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Configurations;

public sealed class OutboxRecoveryConfiguration : IEntityTypeConfiguration<OutboxRecoveryEntity>
{
    public void Configure(EntityTypeBuilder<OutboxRecoveryEntity> builder)
    {
        builder.ToTable("outbox_recoveries");
        builder.HasKey(recovery => recovery.OperationId);
        builder.Property(recovery => recovery.OperationId).HasColumnName("operation_id").ValueGeneratedNever();
        builder.Property(recovery => recovery.EventId).HasColumnName("event_id");
        builder.Property(recovery => recovery.UserId).HasColumnName("user_id");
        builder.Property(recovery => recovery.PreviousGeneration).HasColumnName("previous_generation");
        builder.Property(recovery => recovery.PreviousAttemptCount).HasColumnName("previous_attempt_count");
        builder.Property(recovery => recovery.PreviousTerminalFailedAt).HasColumnName("previous_terminal_failed_at");
        builder.Property(recovery => recovery.PreviousLastFailureAt).HasColumnName("previous_last_failure_at");
        builder.Property(recovery => recovery.PreviousFailureCategory)
            .HasColumnName("previous_failure_category").HasConversion<string>().HasMaxLength(32);
        builder.Property(recovery => recovery.DatabasePrincipal).HasColumnName("database_principal").HasMaxLength(128);
        builder.Property(recovery => recovery.RecoveredAt).HasColumnName("recovered_at");
        builder.HasIndex(recovery => recovery.EventId);
    }
}
