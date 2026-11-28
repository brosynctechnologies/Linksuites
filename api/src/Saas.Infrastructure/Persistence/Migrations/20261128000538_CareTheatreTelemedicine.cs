using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CareTheatreTelemedicine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "procedure_id",
                table: "care_assignments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "appointments",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "InPerson"); // existing appointments are in person

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "video_room_expires_at",
                table: "appointments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "video_room_name",
                table: "appointments",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "video_room_url",
                table: "appointments",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "theatre_rooms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_theatre_rooms", x => x.id);
                    table.ForeignKey(
                        name: "fk_theatre_rooms_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "theatre_procedures",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    procedure_name = table.Column<string>(type: "text", nullable: false),
                    start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    surgeon_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    anaesthetist_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    scrub_nurse_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    assistant_user_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    admission_id = table.Column<Guid>(type: "uuid", nullable: true),
                    visit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    price_item_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    booked_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cancel_reason = table.Column<string>(type: "text", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    bill_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_theatre_procedures", x => x.id);
                    table.ForeignKey(
                        name: "fk_theatre_procedures_patients_patient_id",
                        column: x => x.patient_id,
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_theatre_procedures_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_theatre_procedures_theatre_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "theatre_rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "operation_notes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    procedure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    surgeon_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    findings = table.Column<string>(type: "text", nullable: true),
                    procedure_done = table.Column<string>(type: "text", nullable: true),
                    complications = table.Column<string>(type: "text", nullable: true),
                    blood_loss_ml = table.Column<int>(type: "integer", nullable: true),
                    post_op_instructions = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    written_by = table.Column<Guid>(type: "uuid", nullable: false),
                    written_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    signed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_operation_notes", x => x.id);
                    table.ForeignKey(
                        name: "fk_operation_notes_patients_patient_id",
                        column: x => x.patient_id,
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_operation_notes_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_operation_notes_theatre_procedures_procedure_id",
                        column: x => x.procedure_id,
                        principalTable: "theatre_procedures",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "theatre_checklist_ticks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    procedure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ticked_by = table.Column<Guid>(type: "uuid", nullable: false),
                    ticked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_theatre_checklist_ticks", x => x.id);
                    table.ForeignKey(
                        name: "fk_theatre_checklist_ticks_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_theatre_checklist_ticks_theatre_procedures_procedure_id",
                        column: x => x.procedure_id,
                        principalTable: "theatre_procedures",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_care_assignments_procedure_id",
                table: "care_assignments",
                column: "procedure_id");

            migrationBuilder.CreateIndex(
                name: "ix_operation_notes_patient_id",
                table: "operation_notes",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ix_operation_notes_procedure_id",
                table: "operation_notes",
                column: "procedure_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_operation_notes_tenant_id",
                table: "operation_notes",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_theatre_checklist_ticks_procedure_id_item",
                table: "theatre_checklist_ticks",
                columns: new[] { "procedure_id", "item" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_theatre_checklist_ticks_tenant_id",
                table: "theatre_checklist_ticks",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_theatre_procedures_patient_id",
                table: "theatre_procedures",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ix_theatre_procedures_room_id",
                table: "theatre_procedures",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_theatre_procedures_tenant_id_patient_id",
                table: "theatre_procedures",
                columns: new[] { "tenant_id", "patient_id" });

            migrationBuilder.CreateIndex(
                name: "ix_theatre_procedures_tenant_id_room_id_start",
                table: "theatre_procedures",
                columns: new[] { "tenant_id", "room_id", "start" });

            migrationBuilder.CreateIndex(
                name: "ix_theatre_procedures_tenant_id_start",
                table: "theatre_procedures",
                columns: new[] { "tenant_id", "start" });

            migrationBuilder.CreateIndex(
                name: "ix_theatre_procedures_tenant_id_surgeon_user_id_start",
                table: "theatre_procedures",
                columns: new[] { "tenant_id", "surgeon_user_id", "start" });

            migrationBuilder.CreateIndex(
                name: "ix_theatre_rooms_tenant_id",
                table: "theatre_rooms",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "operation_notes");

            migrationBuilder.DropTable(
                name: "theatre_checklist_ticks");

            migrationBuilder.DropTable(
                name: "theatre_procedures");

            migrationBuilder.DropTable(
                name: "theatre_rooms");

            migrationBuilder.DropIndex(
                name: "ix_care_assignments_procedure_id",
                table: "care_assignments");

            migrationBuilder.DropColumn(
                name: "procedure_id",
                table: "care_assignments");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "video_room_expires_at",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "video_room_name",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "video_room_url",
                table: "appointments");
        }
    }
}
