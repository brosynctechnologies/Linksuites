using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SecOrderPublicToken : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "public_token",
                table: "orders",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            // Security pass: every existing order gets its own random link token (two random UUIDs as 64 lower-case hex characters) before
            // the unique index; new orders get 32 from the application.
            migrationBuilder.Sql("""
                UPDATE orders SET public_token = replace(gen_random_uuid()::text || gen_random_uuid()::text, '-', '') WHERE public_token = '';
                """);

            migrationBuilder.CreateIndex(
                name: "ix_orders_public_token",
                table: "orders",
                column: "public_token",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_orders_public_token",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "public_token",
                table: "orders");
        }
    }
}
