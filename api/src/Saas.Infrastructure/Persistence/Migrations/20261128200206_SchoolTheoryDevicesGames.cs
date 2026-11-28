using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SchoolTheoryDevicesGames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "play_high_scores_enabled",
                table: "school_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "device_sign_in_enabled",
                table: "school_classes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "play_scores_reset_at",
                table: "school_classes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "answer_text",
                table: "cbt_attempt_items",
                type: "character varying(5000)",
                maxLength: 5000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "cbt_attempt_items",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Objective");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "marked_at",
                table: "cbt_attempt_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "marked_by",
                table: "cbt_attempt_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "teacher_comment",
                table: "cbt_attempt_items",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "guide",
                table: "bank_questions",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "bank_questions",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Objective");

            migrationBuilder.CreateTable(
                name: "class_device_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    class_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_class_device_links", x => x.id);
                    table.ForeignKey(
                        name: "fk_class_device_links_school_classes_class_id",
                        column: x => x.class_id,
                        principalTable: "school_classes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_class_device_links_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "class_devices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    class_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    label = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    registered_by = table.Column<Guid>(type: "uuid", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_class_devices", x => x.id);
                    table.ForeignKey(
                        name: "fk_class_devices_school_classes_class_id",
                        column: x => x.class_id,
                        principalTable: "school_classes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_class_devices_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "play_rounds",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    class_id = table.Column<Guid>(type: "uuid", nullable: false),
                    game = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    items = table.Column<string>(type: "jsonb", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    score = table.Column<int>(type: "integer", nullable: true),
                    max_score = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_play_rounds", x => x.id);
                    table.ForeignKey(
                        name: "fk_play_rounds_school_classes_class_id",
                        column: x => x.class_id,
                        principalTable: "school_classes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_play_rounds_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_play_rounds_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pupil_sign_in_codes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code_hash = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    failed_count = table.Column<int>(type: "integer", nullable: false),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    set_by = table.Column<Guid>(type: "uuid", nullable: false),
                    set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pupil_sign_in_codes", x => x.id);
                    table.ForeignKey(
                        name: "fk_pupil_sign_in_codes_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pupil_sign_in_codes_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pupil_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pupil_sessions", x => x.id);
                    table.ForeignKey(
                        name: "fk_pupil_sessions_class_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "class_devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pupil_sessions_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pupil_sessions_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_class_device_links_class_id",
                table: "class_device_links",
                column: "class_id");

            migrationBuilder.CreateIndex(
                name: "ix_class_device_links_code_hash",
                table: "class_device_links",
                column: "code_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_class_device_links_tenant_id",
                table: "class_device_links",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_class_devices_class_id",
                table: "class_devices",
                column: "class_id");

            migrationBuilder.CreateIndex(
                name: "ix_class_devices_tenant_id",
                table: "class_devices",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_class_devices_token_hash",
                table: "class_devices",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_play_rounds_class_id_game_finished_at",
                table: "play_rounds",
                columns: new[] { "class_id", "game", "finished_at" });

            migrationBuilder.CreateIndex(
                name: "ix_play_rounds_student_id",
                table: "play_rounds",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "ix_play_rounds_tenant_id",
                table: "play_rounds",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_pupil_sessions_device_id",
                table: "pupil_sessions",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "ix_pupil_sessions_student_id",
                table: "pupil_sessions",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "ix_pupil_sessions_tenant_id",
                table: "pupil_sessions",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_pupil_sessions_token_hash",
                table: "pupil_sessions",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pupil_sign_in_codes_student_id",
                table: "pupil_sign_in_codes",
                column: "student_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pupil_sign_in_codes_tenant_id",
                table: "pupil_sign_in_codes",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "class_device_links");

            migrationBuilder.DropTable(
                name: "play_rounds");

            migrationBuilder.DropTable(
                name: "pupil_sessions");

            migrationBuilder.DropTable(
                name: "pupil_sign_in_codes");

            migrationBuilder.DropTable(
                name: "class_devices");

            migrationBuilder.DropColumn(
                name: "play_high_scores_enabled",
                table: "school_profiles");

            migrationBuilder.DropColumn(
                name: "device_sign_in_enabled",
                table: "school_classes");

            migrationBuilder.DropColumn(
                name: "play_scores_reset_at",
                table: "school_classes");

            migrationBuilder.DropColumn(
                name: "answer_text",
                table: "cbt_attempt_items");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "cbt_attempt_items");

            migrationBuilder.DropColumn(
                name: "marked_at",
                table: "cbt_attempt_items");

            migrationBuilder.DropColumn(
                name: "marked_by",
                table: "cbt_attempt_items");

            migrationBuilder.DropColumn(
                name: "teacher_comment",
                table: "cbt_attempt_items");

            migrationBuilder.DropColumn(
                name: "guide",
                table: "bank_questions");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "bank_questions");
        }
    }
}
