using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPositionMonitoring : Migration
    {
        private static readonly string[] MonitoringColumns = ["position_id", "monitoring_occurred_at", "assessment_id"];
        private static readonly bool[] MonitoringDescending = [false, true, true];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "monitoring_changes_json",
                table: "position_assessment_comparisons",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "monitoring_evidence_json",
                table: "position_assessment_comparisons",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "monitoring_occurred_at",
                table: "position_assessment_comparisons",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_assessment_comparisons_monitoring",
                table: "position_assessment_comparisons",
                columns: MonitoringColumns,
                descending: MonitoringDescending,
                filter: "monitoring_occurred_at IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_assessment_comparisons_monitoring",
                table: "position_assessment_comparisons",
                sql: "(monitoring_occurred_at IS NULL AND monitoring_changes_json IS NULL) OR (monitoring_occurred_at IS NOT NULL AND monitoring_changes_json IS NOT NULL AND previous_assessment_id IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_assessment_comparisons_monitoring",
                table: "position_assessment_comparisons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_assessment_comparisons_monitoring",
                table: "position_assessment_comparisons");

            migrationBuilder.DropColumn(
                name: "monitoring_changes_json",
                table: "position_assessment_comparisons");

            migrationBuilder.DropColumn(
                name: "monitoring_evidence_json",
                table: "position_assessment_comparisons");

            migrationBuilder.DropColumn(
                name: "monitoring_occurred_at",
                table: "position_assessment_comparisons");
        }
    }
}
