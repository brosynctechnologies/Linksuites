using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Group1Leftovers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "nhia_number",
                table: "patients",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "nin",
                table: "patients",
                type: "character varying(11)",
                maxLength: 11,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "hidden",
                table: "listing_media",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_patients_tenant_id_nhia_number",
                table: "patients",
                columns: new[] { "tenant_id", "nhia_number" },
                unique: true,
                filter: "nhia_number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_patients_tenant_id_nin",
                table: "patients",
                columns: new[] { "tenant_id", "nin" },
                unique: true,
                filter: "nin IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_patients_tenant_id_nhia_number",
                table: "patients");

            migrationBuilder.DropIndex(
                name: "ix_patients_tenant_id_nin",
                table: "patients");

            migrationBuilder.DropColumn(
                name: "nhia_number",
                table: "patients");

            migrationBuilder.DropColumn(
                name: "nin",
                table: "patients");

            migrationBuilder.DropColumn(
                name: "hidden",
                table: "listing_media");
        }
    }
}
