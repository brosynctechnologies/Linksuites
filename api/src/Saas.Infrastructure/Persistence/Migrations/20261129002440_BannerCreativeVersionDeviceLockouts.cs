using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BannerCreativeVersionDeviceLockouts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "lockouts",
                table: "pupil_sign_in_codes",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "failed_codes",
                table: "class_devices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "failed_since",
                table: "class_devices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "creative_version",
                table: "banner_bookings",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "lockouts",
                table: "pupil_sign_in_codes");

            migrationBuilder.DropColumn(
                name: "failed_codes",
                table: "class_devices");

            migrationBuilder.DropColumn(
                name: "failed_since",
                table: "class_devices");

            migrationBuilder.DropColumn(
                name: "creative_version",
                table: "banner_bookings");
        }
    }
}
