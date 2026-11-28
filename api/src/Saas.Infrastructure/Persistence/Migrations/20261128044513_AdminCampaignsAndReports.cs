using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AdminCampaignsAndReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "marketing_opt_out_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "email_campaigns",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    body = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    products = table.Column<string>(type: "jsonb", nullable: false),
                    plan_codes = table.Column<string>(type: "jsonb", nullable: false),
                    active_within_days = table.Column<int>(type: "integer", nullable: true),
                    all_members = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    scheduled_for = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_campaigns", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "saved_reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    measures = table.Column<string>(type: "jsonb", nullable: false),
                    products = table.Column<string>(type: "jsonb", nullable: false),
                    period = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    from = table.Column<DateOnly>(type: "date", nullable: false),
                    to = table.Column<DateOnly>(type: "date", nullable: false),
                    by_product = table.Column<bool>(type: "boolean", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_saved_reports", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "email_campaign_recipients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    campaign_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    notification_id = table.Column<Guid>(type: "uuid", nullable: true),
                    queued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    unsubscribed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_campaign_recipients", x => x.id);
                    table.ForeignKey(
                        name: "fk_email_campaign_recipients_email_campaigns_campaign_id",
                        column: x => x.campaign_id,
                        principalTable: "email_campaigns",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_email_campaign_recipients_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_email_campaign_recipients_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_tenants_created_at",
                table: "tenants",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_stays_created_at",
                table: "stays",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_sms_purchases_paid_at",
                table: "sms_purchases",
                column: "paid_at");

            migrationBuilder.CreateIndex(
                name: "ix_payments_created_at",
                table: "payments",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_course_orders_created_at",
                table: "course_orders",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_boosts_created_at",
                table: "boosts",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_email_campaign_recipients_campaign_id_user_id",
                table: "email_campaign_recipients",
                columns: new[] { "campaign_id", "user_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_email_campaign_recipients_queued_at",
                table: "email_campaign_recipients",
                column: "queued_at");

            migrationBuilder.CreateIndex(
                name: "ix_email_campaign_recipients_status_created_at",
                table: "email_campaign_recipients",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_email_campaign_recipients_tenant_id",
                table: "email_campaign_recipients",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_email_campaign_recipients_user_id",
                table: "email_campaign_recipients",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_email_campaigns_status_scheduled_for",
                table: "email_campaigns",
                columns: new[] { "status", "scheduled_for" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_campaign_recipients");

            migrationBuilder.DropTable(
                name: "saved_reports");

            migrationBuilder.DropTable(
                name: "email_campaigns");

            migrationBuilder.DropIndex(
                name: "ix_tenants_created_at",
                table: "tenants");

            migrationBuilder.DropIndex(
                name: "ix_stays_created_at",
                table: "stays");

            migrationBuilder.DropIndex(
                name: "ix_sms_purchases_paid_at",
                table: "sms_purchases");

            migrationBuilder.DropIndex(
                name: "ix_payments_created_at",
                table: "payments");

            migrationBuilder.DropIndex(
                name: "ix_course_orders_created_at",
                table: "course_orders");

            migrationBuilder.DropIndex(
                name: "ix_boosts_created_at",
                table: "boosts");

            migrationBuilder.DropColumn(
                name: "marketing_opt_out_at",
                table: "users");
        }
    }
}
