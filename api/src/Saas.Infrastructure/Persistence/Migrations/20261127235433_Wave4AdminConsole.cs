using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Wave4AdminConsole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "refund_alerted_at",
                table: "payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "refund_attempts",
                table: "payments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "refund_note",
                table: "payments",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "refund_pending_since",
                table: "payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "refund_reason",
                table: "payments",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "refunded_at",
                table: "payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "refunded_by_user_id",
                table: "payments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "refunded_minor",
                table: "payments",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateIndex(
                name: "ix_payments_refund_pending_since",
                table: "payments",
                column: "refund_pending_since",
                filter: "refund_pending_since IS NOT NULL");

            // Plan payments marked Refunded before refunds were recorded returned the whole payment (the payments list counted them so).
            migrationBuilder.Sql("UPDATE payments SET refunded_minor = amount_minor WHERE status = 'Refunded' AND refunded_minor = 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_payments_refund_pending_since",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "refund_alerted_at",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "refund_attempts",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "refund_note",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "refund_pending_since",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "refund_reason",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "refunded_at",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "refunded_by_user_id",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "refunded_minor",
                table: "payments");
        }
    }
}
