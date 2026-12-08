using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Configurations;

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessageEntity>
{
    public void Configure(EntityTypeBuilder<OutboxMessageEntity> builder)
    {
        builder.ToTable("outbox_messages", table =>
        {
            table.HasCheckConstraint(
                "ck_outbox_messages_schema_version_positive",
                "schema_version > 0");
            table.HasCheckConstraint(
                "ck_outbox_messages_attempt_count_non_negative",
                "attempt_count >= 0");
            table.HasCheckConstraint("ck_outbox_messages_delivery_generation", "delivery_generation >= 0");
            table.HasCheckConstraint("ck_outbox_messages_exclusive_outcome",
                "processed_at IS NULL OR terminal_failed_at IS NULL");
            table.HasCheckConstraint("ck_outbox_messages_lifecycle_key",
                "(lifecycle_user_id IS NULL AND lifecycle_position_id IS NULL AND lifecycle_sequence IS NULL) OR " +
                "(lifecycle_user_id IS NOT NULL AND lifecycle_position_id IS NOT NULL AND lifecycle_sequence IS NOT NULL AND lifecycle_sequence > 0)");
        });
        builder.HasKey(message => message.EventId);

        builder.Property(message => message.EventId)
            .HasColumnName("event_id")
            .HasColumnType("uuid")
            .ValueGeneratedNever();
        builder.Property(message => message.EventType)
            .HasColumnName("event_type")
            .HasMaxLength(128)
            .IsRequired();
        builder.Property(message => message.SchemaVersion)
            .HasColumnName("schema_version")
            .IsRequired();
        builder.Property(message => message.OccurredAt)
            .HasColumnName("occurred_at")
            .HasColumnType("timestamp with time zone")
            .IsRequired();
        builder.Property(message => message.Payload)
            .HasColumnName("payload")
            .HasColumnType("jsonb")
            .IsRequired();
        builder.Property(message => message.CreatedAt)
            .HasColumnName("created_at")
            .HasColumnType("timestamp with time zone")
            .IsRequired();
        builder.Property(message => message.AttemptCount)
            .HasColumnName("attempt_count")
            .HasDefaultValue(0)
            .IsRequired();
        builder.Property(message => message.NextAttemptAt)
            .HasColumnName("next_attempt_at")
            .HasColumnType("timestamp with time zone")
            .IsRequired();
        builder.Property(message => message.ClaimedAt)
            .HasColumnName("claimed_at")
            .HasColumnType("timestamp with time zone");
        builder.Property(message => message.ClaimedBy)
            .HasColumnName("claimed_by")
            .HasMaxLength(128);
        builder.Property(message => message.ClaimToken)
            .HasColumnName("claim_token")
            .HasColumnType("uuid");
        builder.Property(message => message.ClaimExpiresAt)
            .HasColumnName("claim_expires_at")
            .HasColumnType("timestamp with time zone");
        builder.Property(message => message.ProcessedAt)
            .HasColumnName("processed_at")
            .HasColumnType("timestamp with time zone");

        builder.Ignore(message => message.LifecycleKey);
        builder.Property(message => message.TerminalFailedAt).HasColumnName("terminal_failed_at");
        builder.Property(message => message.LastFailureAt).HasColumnName("last_failure_at");
        builder.Property(message => message.LastFailureCategory)
            .HasColumnName("last_failure_category").HasConversion<string>().HasMaxLength(32);
        builder.Property(message => message.DeliveryGeneration).HasColumnName("delivery_generation").HasDefaultValue(0);
        builder.Property(message => message.LifecycleUserId).HasColumnName("lifecycle_user_id");
        builder.Property(message => message.LifecyclePositionId).HasColumnName("lifecycle_position_id");
        builder.Property(message => message.LifecycleSequence).HasColumnName("lifecycle_sequence");
        builder.Property(message => message.LifecycleGap).HasColumnName("lifecycle_gap").HasDefaultValue(false);
        builder.HasIndex(message => new
            {
                message.LifecycleUserId, message.LifecyclePositionId, message.LifecycleSequence, message.EventId,
            })
            .HasFilter("processed_at IS NULL AND lifecycle_position_id IS NOT NULL")
            .HasDatabaseName("ix_outbox_messages_lifecycle_pending");

        builder.HasIndex(message => new
        {
            message.NextAttemptAt,
            message.CreatedAt,
        })
        .HasFilter("processed_at IS NULL AND terminal_failed_at IS NULL")
        .HasDatabaseName("ix_outbox_messages_pending");

        builder.HasIndex(message => message.ClaimExpiresAt)
            .HasFilter("processed_at IS NULL AND terminal_failed_at IS NULL")
            .HasDatabaseName("ix_outbox_messages_claim_expiry");
    }
}
