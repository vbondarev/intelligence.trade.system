using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Configurations;

internal sealed class PositionAssessmentComparisonConfiguration : IEntityTypeConfiguration<PositionAssessmentComparisonEntity>
{
    public void Configure(EntityTypeBuilder<PositionAssessmentComparisonEntity> builder)
    {
        builder.ToTable("position_assessment_comparisons", table =>
            table.HasCheckConstraint("ck_assessment_comparisons_monitoring",
                "(monitoring_occurred_at IS NULL AND monitoring_changes_json IS NULL) OR " +
                "(monitoring_occurred_at IS NOT NULL AND monitoring_changes_json IS NOT NULL AND previous_assessment_id IS NOT NULL)"));
        builder.HasKey(comparison => comparison.AssessmentId);
        builder.Property(comparison => comparison.AssessmentId).HasColumnName("assessment_id").ValueGeneratedNever();
        builder.Property(comparison => comparison.PositionId).HasColumnName("position_id");
        builder.Property(comparison => comparison.PreviousAssessmentId).HasColumnName("previous_assessment_id");
        builder.Property(comparison => comparison.SchemaVersion).HasColumnName("schema_version");
        builder.Property(comparison => comparison.ResultJson).HasColumnName("result_json").HasColumnType("jsonb");
        builder.Property(comparison => comparison.MonitoringEvidenceJson).HasColumnName("monitoring_evidence_json").HasColumnType("jsonb");
        builder.Property(comparison => comparison.MonitoringOccurredAt).HasColumnName("monitoring_occurred_at");
        builder.Property(comparison => comparison.MonitoringChangesJson).HasColumnName("monitoring_changes_json").HasColumnType("jsonb");
        builder.HasIndex(comparison => new { comparison.PositionId, comparison.MonitoringOccurredAt, comparison.AssessmentId })
            .HasDatabaseName("ix_assessment_comparisons_monitoring")
            .IsDescending(false, true, true)
            .HasFilter("monitoring_occurred_at IS NOT NULL");

        builder.HasOne<PositionAssessmentEntity>()
            .WithMany()
            .HasForeignKey(comparison => new { comparison.AssessmentId, comparison.PositionId })
            .HasPrincipalKey(assessment => new { assessment.Id, assessment.PositionId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assessment_comparisons_current");
        builder.HasOne<PositionAssessmentEntity>()
            .WithMany()
            .HasForeignKey(comparison => new { comparison.PreviousAssessmentId, comparison.PositionId })
            .HasPrincipalKey(assessment => new { assessment.Id, assessment.PositionId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_assessment_comparisons_previous");
    }
}