using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPositionEvaluationSchedules : Migration
    {
        private static readonly string[] DueIndexColumns = ["next_check_at", "position_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "position_evaluation_schedules",
                columns: table => new
                {
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    next_check_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_succeeded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    lease_token = table.Column<Guid>(type: "uuid", nullable: true),
                    lease_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_position_evaluation_schedules", x => x.position_id);
                    table.CheckConstraint("ck_position_evaluation_schedules_lease", "(lease_token IS NULL) = (lease_until IS NULL)");
                    table.ForeignKey(
                        name: "fk_position_evaluation_schedules_positions",
                        column: x => x.position_id,
                        principalTable: "positions",
                        principalColumn: "position_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_positions_evaluation_schedule_discovery",
                table: "positions",
                column: "position_id",
                filter: "\"tracking_state\" <> 'Closed'");

            migrationBuilder.CreateIndex(
                name: "ix_position_evaluation_schedules_due",
                table: "position_evaluation_schedules",
                columns: DueIndexColumns);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "position_evaluation_schedules");

            migrationBuilder.DropIndex(
                name: "ix_positions_evaluation_schedule_discovery",
                table: "positions");
        }
    }
}
