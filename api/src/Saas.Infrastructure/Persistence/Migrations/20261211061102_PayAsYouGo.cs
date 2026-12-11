using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PayAsYouGo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "overage_settled_at",
                table: "subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "unit_prices",
                table: "subscriptions",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "minimum_minor",
                table: "plans",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "pricing",
                table: "plans",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Fixed"); // every existing plan has one fixed price

            migrationBuilder.AddColumn<string>(
                name: "unit_prices",
                table: "plans",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.CreateTable(
                name: "payg_rates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    unit_prices = table.Column<string>(type: "jsonb", nullable: false),
                    minimum_minor = table.Column<long>(type: "bigint", nullable: false),
                    note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    set_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payg_rates", x => x.id);
                    table.ForeignKey(
                        name: "fk_payg_rates_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_payg_rates_tenant_id_product",
                table: "payg_rates",
                columns: new[] { "tenant_id", "product" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payg_rates");

            migrationBuilder.DropColumn(
                name: "overage_settled_at",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "unit_prices",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "minimum_minor",
                table: "plans");

            migrationBuilder.DropColumn(
                name: "pricing",
                table: "plans");

            migrationBuilder.DropColumn(
                name: "unit_prices",
                table: "plans");
        }
    }
}
