using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationEventOutboxResilience : Migration
    {
        /// <inheritdoc />
        private static readonly string[] LifecycleColumns =
            ["lifecycle_user_id", "lifecycle_position_id", "lifecycle_sequence", "event_id"];
        private static readonly string[] PendingColumns = ["next_attempt_at", "created_at"];

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_messages_claim_expiry",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "ix_outbox_messages_pending",
                table: "outbox_messages");

            migrationBuilder.AddColumn<int>(
                name: "delivery_generation",
                table: "outbox_messages",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_failure_at",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_failure_category",
                table: "outbox_messages",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "lifecycle_gap",
                table: "outbox_messages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "lifecycle_position_id",
                table: "outbox_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "lifecycle_sequence",
                table: "outbox_messages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "lifecycle_user_id",
                table: "outbox_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "terminal_failed_at",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                WITH candidates AS (
                    SELECT event_id, event_type, schema_version, occurred_at,
                           payload ->> 'eventId' AS payload_event_id,
                           payload ->> 'eventType' AS payload_event_type,
                           payload ->> 'schemaVersion' AS payload_schema_version,
                           payload ->> 'userId' AS user_id,
                           payload ->> 'exchangeAccountId' AS account_id,
                           payload ->> 'positionId' AS position_id,
                           payload ->> 'positionChangeSequence' AS sequence,
                           payload ->> 'positionChangeKind' AS kind,
                           regexp_replace(payload ->> 'occurredAt',
                               '(\.[0-9]{6})[0-9]+([+-][0-9]{2}:[0-9]{2}|Z)$', '\1\2') AS payload_time
                    FROM outbox_messages
                    WHERE event_type IN ('position.opened', 'position.changed', 'position.closed')
                ), decoded AS (
                    SELECT event_id, event_type, occurred_at, kind,
                           CASE WHEN pg_input_is_valid(user_id, 'uuid') THEN user_id::uuid END AS user_id,
                           CASE WHEN pg_input_is_valid(account_id, 'uuid') THEN account_id::uuid END AS account_id,
                           CASE WHEN pg_input_is_valid(position_id, 'uuid') THEN position_id::uuid END AS position_id,
                           CASE WHEN pg_input_is_valid(sequence, 'integer') THEN sequence::integer END AS sequence,
                           CASE WHEN pg_input_is_valid(payload_time, 'timestamp with time zone')
                                THEN payload_time::timestamptz END AS payload_time
                    FROM candidates
                    WHERE schema_version = 1 AND payload_schema_version = '1' AND payload_event_type = event_type
                      AND CASE WHEN pg_input_is_valid(payload_event_id, 'uuid')
                               THEN payload_event_id::uuid END = event_id
                ), proven AS (
                    SELECT decoded.event_id, decoded.user_id, decoded.position_id, decoded.sequence
                    FROM decoded
                    JOIN positions AS position
                      ON position.position_id = decoded.position_id AND position.exchange_account_id = decoded.account_id
                    JOIN exchange_accounts AS account
                      ON account.exchange_account_id = decoded.account_id AND account.user_id = decoded.user_id
                    JOIN position_changes AS change
                      ON change.position_id = position.position_id AND change.sequence = decoded.sequence
                     AND change.occurred_at = decoded.occurred_at AND change.kind = decoded.kind
                    WHERE decoded.payload_time = decoded.occurred_at
                      AND (decoded.event_type, change.kind) IN (
                          ('position.opened', 'New'), ('position.closed', 'Closed'),
                          ('position.changed', 'Updated'), ('position.changed', 'Increased'),
                          ('position.changed', 'Reduced'), ('position.changed', 'MarkedUnknown'),
                          ('position.changed', 'MarkedStale'), ('position.changed', 'Recovered'))
                )
                UPDATE outbox_messages AS message
                SET lifecycle_user_id = proven.user_id,
                    lifecycle_position_id = proven.position_id,
                    lifecycle_sequence = proven.sequence,
                    lifecycle_gap = proven.event_id IS NULL
                FROM candidates
                LEFT JOIN proven ON proven.event_id = candidates.event_id
                WHERE message.event_id = candidates.event_id
                """);
            migrationBuilder.CreateTable(
                name: "outbox_recoveries",
                columns: table => new
                {
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_generation = table.Column<int>(type: "integer", nullable: false),
                    previous_attempt_count = table.Column<int>(type: "integer", nullable: false),
                    previous_terminal_failed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    previous_last_failure_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    previous_failure_category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    database_principal = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    recovered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbox_recoveries", x => x.operation_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_claim_expiry",
                table: "outbox_messages",
                column: "claim_expires_at",
                filter: "processed_at IS NULL AND terminal_failed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_lifecycle_pending",
                table: "outbox_messages",
                columns: LifecycleColumns,
                filter: "processed_at IS NULL AND lifecycle_position_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_pending",
                table: "outbox_messages",
                columns: PendingColumns,
                filter: "processed_at IS NULL AND terminal_failed_at IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_messages_delivery_generation",
                table: "outbox_messages",
                sql: "delivery_generation >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_messages_exclusive_outcome",
                table: "outbox_messages",
                sql: "processed_at IS NULL OR terminal_failed_at IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_outbox_messages_lifecycle_key",
                table: "outbox_messages",
                sql: "(lifecycle_user_id IS NULL AND lifecycle_position_id IS NULL AND lifecycle_sequence IS NULL) OR (lifecycle_user_id IS NOT NULL AND lifecycle_position_id IS NOT NULL AND lifecycle_sequence IS NOT NULL AND lifecycle_sequence > 0)");

            migrationBuilder.CreateIndex(
                name: "IX_outbox_recoveries_event_id",
                table: "outbox_recoveries",
                column: "event_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outbox_recoveries");

            migrationBuilder.DropIndex(
                name: "ix_outbox_messages_claim_expiry",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "ix_outbox_messages_lifecycle_pending",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "ix_outbox_messages_pending",
                table: "outbox_messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_messages_delivery_generation",
                table: "outbox_messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_messages_exclusive_outcome",
                table: "outbox_messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_outbox_messages_lifecycle_key",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "delivery_generation",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "last_failure_at",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "last_failure_category",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "lifecycle_gap",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "lifecycle_position_id",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "lifecycle_sequence",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "lifecycle_user_id",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "terminal_failed_at",
                table: "outbox_messages");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_claim_expiry",
                table: "outbox_messages",
                column: "claim_expires_at",
                filter: "\"processed_at\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_pending",
                table: "outbox_messages",
                columns: PendingColumns,
                filter: "\"processed_at\" IS NULL");
        }
    }
}
