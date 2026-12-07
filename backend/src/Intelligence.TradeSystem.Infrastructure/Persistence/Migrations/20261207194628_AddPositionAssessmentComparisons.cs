using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPositionAssessmentComparisons : Migration
    {
        private static readonly string[] AssessmentScopeColumns = ["position_assessment_id", "position_id"];
        private static readonly string[] PositionOrderColumns = ["position_id", "write_order"];
        private static readonly bool[] PositionOrderDescending = [false, true];
        private static readonly string[] CurrentScopeColumns = ["assessment_id", "position_id"];
        private static readonly string[] PreviousScopeColumns = ["previous_assessment_id", "position_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "position_assessment_write_order");

            migrationBuilder.AddColumn<long>(
                name: "write_order",
                table: "position_assessments",
                type: "bigint",
                nullable: true);

            // Не присваивать номера историческим оценкам при миграции.
            migrationBuilder.Sql("""
                ALTER TABLE position_assessments
                ALTER COLUMN write_order SET DEFAULT nextval('position_assessment_write_order');
                """);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_position_assessments_position_assessment_id_position_id",
                table: "position_assessments",
                columns: AssessmentScopeColumns);

            migrationBuilder.CreateTable(
                name: "position_assessment_comparisons",
                columns: table => new
                {
                    assessment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_assessment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    schema_version = table.Column<int>(type: "integer", nullable: false),
                    result_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_position_assessment_comparisons", x => x.assessment_id);
                    table.ForeignKey(
                        name: "fk_assessment_comparisons_current",
                        columns: x => new { x.assessment_id, x.position_id },
                        principalTable: "position_assessments",
                        principalColumns: AssessmentScopeColumns,
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_assessment_comparisons_previous",
                        columns: x => new { x.previous_assessment_id, x.position_id },
                        principalTable: "position_assessments",
                        principalColumns: AssessmentScopeColumns,
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_position_assessments_position_write_order",
                table: "position_assessments",
                columns: PositionOrderColumns,
                descending: PositionOrderDescending,
                filter: "write_order IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_position_assessments_write_order",
                table: "position_assessments",
                column: "write_order",
                unique: true,
                filter: "write_order IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_position_assessment_comparisons_assessment_id_position_id",
                table: "position_assessment_comparisons",
                columns: CurrentScopeColumns);

            migrationBuilder.CreateIndex(
                name: "IX_position_assessment_comparisons_previous_assessment_id_posi~",
                table: "position_assessment_comparisons",
                columns: PreviousScopeColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "position_assessment_comparisons");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_position_assessments_position_assessment_id_position_id",
                table: "position_assessments");

            migrationBuilder.DropIndex(
                name: "ix_position_assessments_position_write_order",
                table: "position_assessments");

            migrationBuilder.DropIndex(
                name: "ux_position_assessments_write_order",
                table: "position_assessments");

            migrationBuilder.DropColumn(
                name: "write_order",
                table: "position_assessments");

            migrationBuilder.DropSequence(
                name: "position_assessment_write_order");
        }
    }
}
