using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPositionEvaluationSignals : Migration
    {
        private static readonly string[] RecommendationDue = ["next_evaluation_at", "position_id"];
        private static readonly string[] PortfolioWorkDue = ["last_served_at", "exchange_account_id"];
        private static readonly string[] SignalDue = ["requested_at", "position_id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "position_evaluation_portfolio_work",
                columns: table => new
                {
                    exchange_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dirty_version = table.Column<long>(type: "bigint", nullable: false),
                    handled_version = table.Column<long>(type: "bigint", nullable: false),
                    reading_version = table.Column<long>(type: "bigint", nullable: true),
                    last_served_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    upper_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    upper_id = table.Column<long>(type: "bigint", nullable: true),
                    checkpoint_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    checkpoint_id = table.Column<long>(type: "bigint", nullable: true),
                    checkpoint_decision = table.Column<string>(type: "text", nullable: true),
                    transition_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    transition_id = table.Column<long>(type: "bigint", nullable: true),
                    position_cursor = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_position_evaluation_portfolio_work", x => x.exchange_account_id);
                    table.ForeignKey(
                        name: "fk_position_evaluation_portfolio_work_account",
                        column: x => x.exchange_account_id,
                        principalTable: "exchange_accounts",
                        principalColumn: "exchange_account_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "position_evaluation_signals",
                columns: table => new
                {
                    position_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lifecycle_seen = table.Column<int>(type: "integer", nullable: false),
                    lifecycle_attempted = table.Column<int>(type: "integer", nullable: false),
                    lifecycle_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    portfolio_attempted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    portfolio_attempted_id = table.Column<long>(type: "bigint", nullable: true),
                    portfolio_transition_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    portfolio_transition_id = table.Column<long>(type: "bigint", nullable: true),
                    portfolio_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    recommendation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recommendation_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true, computedColumnSql: "LEAST(lifecycle_requested_at, portfolio_requested_at, liquidation_requested_at, adverse_move_requested_at)", stored: true),
                    adverse_move_attempted = table.Column<bool>(type: "boolean", nullable: false),
                    adverse_move_entered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    adverse_move_observed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    adverse_move_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    liquidation_attempted = table.Column<bool>(type: "boolean", nullable: false),
                    liquidation_entered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    liquidation_observed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    liquidation_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_position_evaluation_signals", x => x.position_id);
                    table.ForeignKey(
                        name: "fk_position_evaluation_signals_schedule",
                        column: x => x.position_id,
                        principalTable: "position_evaluation_schedules",
                        principalColumn: "position_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_recommendations_evaluation_due",
                table: "recommendations",
                columns: RecommendationDue,
                filter: " \"status\" IN ('Active', 'Acknowledged') AND \"next_evaluation_at\" IS NOT NULL AND \"continuation_context_json\" IS NOT NULL ");

            migrationBuilder.CreateIndex(
                name: "ix_position_evaluation_portfolio_work_due",
                table: "position_evaluation_portfolio_work",
                columns: PortfolioWorkDue,
                filter: "dirty_version <> handled_version");

            migrationBuilder.CreateIndex(
                name: "ix_position_evaluation_signals_requested",
                table: "position_evaluation_signals",
                columns: SignalDue,
                filter: "requested_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "position_evaluation_portfolio_work");

            migrationBuilder.DropTable(
                name: "position_evaluation_signals");

            migrationBuilder.DropIndex(
                name: "ix_recommendations_evaluation_due",
                table: "recommendations");
        }
    }
}
