using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CareHmoMaternity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "hmo_minor",
                table: "patient_bills",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<Guid>(
                name: "hmo_provider_id",
                table: "patient_bills",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "hmo_minor",
                table: "bill_lines",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "hmo_providers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    contact_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    claim_email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    tariff_notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hmo_providers", x => x.id);
                    table.ForeignKey(
                        name: "fk_hmo_providers_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pregnancies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lmp = table.Column<DateOnly>(type: "date", nullable: true),
                    edd = table.Column<DateOnly>(type: "date", nullable: false),
                    gravida = table.Column<int>(type: "integer", nullable: true),
                    parity = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    notes = table.Column<string>(type: "text", nullable: true),
                    booked_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    booked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_reason = table.Column<string>(type: "text", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pregnancies", x => x.id);
                    table.ForeignKey(
                        name: "fk_pregnancies_patients_patient_id",
                        column: x => x.patient_id,
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_pregnancies_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hmo_claims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    encounters = table.Column<int>(type: "integer", nullable: false),
                    total_minor = table.Column<long>(type: "bigint", nullable: false),
                    paid_minor = table.Column<long>(type: "bigint", nullable: false),
                    written_off_minor = table.Column<long>(type: "bigint", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hmo_claims", x => x.id);
                    table.ForeignKey(
                        name: "fk_hmo_claims_hmo_providers_provider_id",
                        column: x => x.provider_id,
                        principalTable: "hmo_providers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_hmo_claims_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "patient_hmo_covers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scheme = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    member_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    expires_on = table.Column<DateOnly>(type: "date", nullable: true),
                    principal = table.Column<bool>(type: "boolean", nullable: false),
                    principal_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_patient_hmo_covers", x => x.id);
                    table.ForeignKey(
                        name: "fk_patient_hmo_covers_hmo_providers_provider_id",
                        column: x => x.provider_id,
                        principalTable: "hmo_providers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_patient_hmo_covers_patients_patient_id",
                        column: x => x.patient_id,
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_patient_hmo_covers_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "antenatal_visits",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pregnancy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    visit_date = table.Column<DateOnly>(type: "date", nullable: false),
                    gestation_days = table.Column<int>(type: "integer", nullable: false),
                    fundal_height_cm = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                    foetal_heart_rate = table.Column<int>(type: "integer", nullable: true),
                    systolic = table.Column<int>(type: "integer", nullable: true),
                    diastolic = table.Column<int>(type: "integer", nullable: true),
                    weight_kg = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: true),
                    urinalysis = table.Column<string>(type: "text", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    flags = table.Column<List<string>>(type: "text[]", nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_antenatal_visits", x => x.id);
                    table.ForeignKey(
                        name: "fk_antenatal_visits_patients_patient_id",
                        column: x => x.patient_id,
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_antenatal_visits_pregnancies_pregnancy_id",
                        column: x => x.pregnancy_id,
                        principalTable: "pregnancies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_antenatal_visits_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "delivery_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pregnancy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    babies = table.Column<string>(type: "jsonb", nullable: false),
                    mother_condition = table.Column<string>(type: "text", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_records", x => x.id);
                    table.ForeignKey(
                        name: "fk_delivery_records_patients_patient_id",
                        column: x => x.patient_id,
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_delivery_records_pregnancies_pregnancy_id",
                        column: x => x.pregnancy_id,
                        principalTable: "pregnancies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_delivery_records_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "postnatal_checks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pregnancy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    check_date = table.Column<DateOnly>(type: "date", nullable: false),
                    systolic = table.Column<int>(type: "integer", nullable: true),
                    diastolic = table.Column<int>(type: "integer", nullable: true),
                    temperature_c = table.Column<decimal>(type: "numeric(4,1)", precision: 4, scale: 1, nullable: true),
                    mother_notes = table.Column<string>(type: "text", nullable: true),
                    baby_notes = table.Column<string>(type: "text", nullable: true),
                    flags = table.Column<List<string>>(type: "text[]", nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_postnatal_checks", x => x.id);
                    table.ForeignKey(
                        name: "fk_postnatal_checks_patients_patient_id",
                        column: x => x.patient_id,
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_postnatal_checks_pregnancies_pregnancy_id",
                        column: x => x.pregnancy_id,
                        principalTable: "pregnancies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_postnatal_checks_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hmo_claim_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    to = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hmo_claim_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_hmo_claim_events_hmo_claims_claim_id",
                        column: x => x.claim_id,
                        principalTable: "hmo_claims",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_hmo_claim_events_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hmo_claim_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bill_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    patient_number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    member_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    scheme = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    bill_number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    diagnosis_codes = table.Column<string>(type: "jsonb", nullable: false),
                    services = table.Column<string>(type: "jsonb", nullable: false),
                    amount_minor = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hmo_claim_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_hmo_claim_lines_hmo_claims_claim_id",
                        column: x => x.claim_id,
                        principalTable: "hmo_claims",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_hmo_claim_lines_patient_bills_bill_id",
                        column: x => x.bill_id,
                        principalTable: "patient_bills",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_hmo_claim_lines_patients_patient_id",
                        column: x => x.patient_id,
                        principalTable: "patients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_hmo_claim_lines_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hmo_payments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount_minor = table.Column<long>(type: "bigint", nullable: false),
                    received_on = table.Column<DateOnly>(type: "date", nullable: false),
                    method = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hmo_payments", x => x.id);
                    table.ForeignKey(
                        name: "fk_hmo_payments_hmo_claims_claim_id",
                        column: x => x.claim_id,
                        principalTable: "hmo_claims",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_hmo_payments_hmo_providers_provider_id",
                        column: x => x.provider_id,
                        principalTable: "hmo_providers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_hmo_payments_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_antenatal_visits_patient_id",
                table: "antenatal_visits",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ix_antenatal_visits_pregnancy_id",
                table: "antenatal_visits",
                column: "pregnancy_id");

            migrationBuilder.CreateIndex(
                name: "ix_antenatal_visits_tenant_id_patient_id",
                table: "antenatal_visits",
                columns: new[] { "tenant_id", "patient_id" });

            migrationBuilder.CreateIndex(
                name: "ix_delivery_records_patient_id",
                table: "delivery_records",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_records_pregnancy_id",
                table: "delivery_records",
                column: "pregnancy_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_delivery_records_tenant_id",
                table: "delivery_records",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_hmo_claim_events_claim_id",
                table: "hmo_claim_events",
                column: "claim_id");

            migrationBuilder.CreateIndex(
                name: "ix_hmo_claim_events_tenant_id",
                table: "hmo_claim_events",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_hmo_claim_lines_bill_id",
                table: "hmo_claim_lines",
                column: "bill_id");

            migrationBuilder.CreateIndex(
                name: "ix_hmo_claim_lines_claim_id",
                table: "hmo_claim_lines",
                column: "claim_id");

            migrationBuilder.CreateIndex(
                name: "ix_hmo_claim_lines_patient_id",
                table: "hmo_claim_lines",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ix_hmo_claim_lines_tenant_id_bill_id",
                table: "hmo_claim_lines",
                columns: new[] { "tenant_id", "bill_id" });

            migrationBuilder.CreateIndex(
                name: "ix_hmo_claims_provider_id",
                table: "hmo_claims",
                column: "provider_id");

            migrationBuilder.CreateIndex(
                name: "ix_hmo_claims_tenant_id_provider_id_month",
                table: "hmo_claims",
                columns: new[] { "tenant_id", "provider_id", "month" });

            migrationBuilder.CreateIndex(
                name: "ix_hmo_payments_claim_id",
                table: "hmo_payments",
                column: "claim_id");

            migrationBuilder.CreateIndex(
                name: "ix_hmo_payments_provider_id",
                table: "hmo_payments",
                column: "provider_id");

            migrationBuilder.CreateIndex(
                name: "ix_hmo_payments_tenant_id_provider_id",
                table: "hmo_payments",
                columns: new[] { "tenant_id", "provider_id" });

            migrationBuilder.CreateIndex(
                name: "ix_hmo_providers_tenant_id_name",
                table: "hmo_providers",
                columns: new[] { "tenant_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_patient_hmo_covers_patient_id",
                table: "patient_hmo_covers",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ix_patient_hmo_covers_provider_id",
                table: "patient_hmo_covers",
                column: "provider_id");

            migrationBuilder.CreateIndex(
                name: "ix_patient_hmo_covers_tenant_id_patient_id",
                table: "patient_hmo_covers",
                columns: new[] { "tenant_id", "patient_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_postnatal_checks_patient_id",
                table: "postnatal_checks",
                column: "patient_id");

            migrationBuilder.CreateIndex(
                name: "ix_postnatal_checks_pregnancy_id",
                table: "postnatal_checks",
                column: "pregnancy_id");

            migrationBuilder.CreateIndex(
                name: "ix_postnatal_checks_tenant_id",
                table: "postnatal_checks",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_pregnancies_tenant_id_patient_id",
                table: "pregnancies",
                columns: new[] { "tenant_id", "patient_id" });

            migrationBuilder.CreateIndex(
                name: "ux_pregnancies_active",
                table: "pregnancies",
                column: "patient_id",
                unique: true,
                filter: "status = 'Active'");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "antenatal_visits");

            migrationBuilder.DropTable(
                name: "delivery_records");

            migrationBuilder.DropTable(
                name: "hmo_claim_events");

            migrationBuilder.DropTable(
                name: "hmo_claim_lines");

            migrationBuilder.DropTable(
                name: "hmo_payments");

            migrationBuilder.DropTable(
                name: "patient_hmo_covers");

            migrationBuilder.DropTable(
                name: "postnatal_checks");

            migrationBuilder.DropTable(
                name: "hmo_claims");

            migrationBuilder.DropTable(
                name: "pregnancies");

            migrationBuilder.DropTable(
                name: "hmo_providers");

            migrationBuilder.DropColumn(
                name: "hmo_minor",
                table: "patient_bills");

            migrationBuilder.DropColumn(
                name: "hmo_provider_id",
                table: "patient_bills");

            migrationBuilder.DropColumn(
                name: "hmo_minor",
                table: "bill_lines");

        }
    }
}
