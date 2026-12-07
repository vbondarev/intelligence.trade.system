using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Configurations;

internal sealed class PositionAssessmentComparisonConfiguration : IEntityTypeConfiguration<PositionAssessmentComparisonEntity>
{
    public void Configure(EntityTypeBuilder<PositionAssessmentComparisonEntity> builder)
    {
        builder.ToTable("position_assessment_comparisons");
        builder.HasKey(comparison => comparison.AssessmentId);
        builder.Property(comparison => comparison.AssessmentId).HasColumnName("assessment_id").ValueGeneratedNever();
        builder.Property(comparison => comparison.PositionId).HasColumnName("position_id");
        builder.Property(comparison => comparison.PreviousAssessmentId).HasColumnName("previous_assessment_id");
        builder.Property(comparison => comparison.SchemaVersion).HasColumnName("schema_version");
        builder.Property(comparison => comparison.ResultJson).HasColumnName("result_json").HasColumnType("jsonb");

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