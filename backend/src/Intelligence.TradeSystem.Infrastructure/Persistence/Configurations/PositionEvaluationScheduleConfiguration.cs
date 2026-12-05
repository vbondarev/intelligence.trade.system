using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Configurations;

public sealed class PositionEvaluationScheduleConfiguration
    : IEntityTypeConfiguration<PositionEvaluationScheduleEntity>
{
    public void Configure(EntityTypeBuilder<PositionEvaluationScheduleEntity> builder)
    {
        builder.ToTable("position_evaluation_schedules", table => table.HasCheckConstraint(
            "ck_position_evaluation_schedules_lease",
            "(lease_token IS NULL) = (lease_until IS NULL)"));
        builder.HasKey(schedule => schedule.PositionId);
        builder.Property(schedule => schedule.PositionId).HasColumnName("position_id").ValueGeneratedNever();
        builder.Property(schedule => schedule.NextCheckAt).HasColumnName("next_check_at");
        builder.Property(schedule => schedule.LastCheckedAt).HasColumnName("last_checked_at");
        builder.Property(schedule => schedule.LastSucceededAt).HasColumnName("last_succeeded_at");
        builder.Property(schedule => schedule.LeaseToken).HasColumnName("lease_token");
        builder.Property(schedule => schedule.LeaseUntil).HasColumnName("lease_until");

        builder.HasOne<PositionEntity>()
            .WithOne()
            .HasForeignKey<PositionEvaluationScheduleEntity>(schedule => schedule.PositionId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_position_evaluation_schedules_positions");

        builder.HasIndex(schedule => new { schedule.NextCheckAt, schedule.PositionId })
            .HasDatabaseName("ix_position_evaluation_schedules_due");
    }
}
