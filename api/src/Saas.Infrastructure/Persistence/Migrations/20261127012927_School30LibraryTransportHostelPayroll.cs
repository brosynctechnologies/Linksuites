using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class School30LibraryTransportHostelPayroll : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_house_master",
                table: "staff_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_librarian",
                table: "staff_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "payroll_run_id",
                table: "school_expenses",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "fee_items",
                type: "character varying(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "Standard");

            migrationBuilder.CreateTable(
                name: "exeat_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    leave_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    return_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    by_parent = table.Column<bool>(type: "boolean", nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exeat_requests", x => x.id);
                    table.ForeignKey(
                        name: "fk_exeat_requests_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_exeat_requests_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hostels",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    gender = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    fee_minor = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hostels", x => x.id);
                    table.ForeignKey(
                        name: "fk_hostels_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "library_books",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    author = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    isbn = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    category = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_library_books", x => x.id);
                    table.ForeignKey(
                        name: "fk_library_books_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "payroll_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    month = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    finalised_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finalised_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    expense_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payroll_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_payroll_runs_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "school_buses",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    plate_no = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    capacity = table.Column<int>(type: "integer", nullable: false),
                    driver_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    driver_phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_school_buses", x => x.id);
                    table.ForeignKey(
                        name: "fk_school_buses_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "staff_salaries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    basic_minor = table.Column<long>(type: "bigint", nullable: false),
                    allowances_json = table.Column<string>(type: "jsonb", nullable: false),
                    deductions_json = table.Column<string>(type: "jsonb", nullable: false),
                    bank_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    account_number = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    account_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_salaries", x => x.id);
                    table.ForeignKey(
                        name: "fk_staff_salaries_staff_profiles_staff_id",
                        column: x => x.staff_id,
                        principalTable: "staff_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_staff_salaries_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hostel_rooms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    hostel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hostel_rooms", x => x.id);
                    table.ForeignKey(
                        name: "fk_hostel_rooms_hostels_hostel_id",
                        column: x => x.hostel_id,
                        principalTable: "hostels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_hostel_rooms_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "library_copies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    book_id = table.Column<Guid>(type: "uuid", nullable: false),
                    accession_no = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    withdrawn = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_library_copies", x => x.id);
                    table.ForeignKey(
                        name: "fk_library_copies_library_books_book_id",
                        column: x => x.book_id,
                        principalTable: "library_books",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_library_copies_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "payslips",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    job_title = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    staff_no = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    basic_minor = table.Column<long>(type: "bigint", nullable: false),
                    allowances_json = table.Column<string>(type: "jsonb", nullable: false),
                    deductions_json = table.Column<string>(type: "jsonb", nullable: false),
                    gross_minor = table.Column<long>(type: "bigint", nullable: false),
                    deductions_minor = table.Column<long>(type: "bigint", nullable: false),
                    net_minor = table.Column<long>(type: "bigint", nullable: false),
                    bank_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    account_number = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    account_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payslips", x => x.id);
                    table.ForeignKey(
                        name: "fk_payslips_payroll_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "payroll_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_payslips_staff_profiles_staff_id",
                        column: x => x.staff_id,
                        principalTable: "staff_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_payslips_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "transport_routes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    fee_minor = table.Column<long>(type: "bigint", nullable: false),
                    bus_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transport_routes", x => x.id);
                    table.ForeignKey(
                        name: "fk_transport_routes_school_buses_bus_id",
                        column: x => x.bus_id,
                        principalTable: "school_buses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_transport_routes_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "hostel_beds",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    label = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hostel_beds", x => x.id);
                    table.ForeignKey(
                        name: "fk_hostel_beds_hostel_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "hostel_rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_hostel_beds_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "library_loans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    copy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    borrower_kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: true),
                    staff_id = table.Column<Guid>(type: "uuid", nullable: true),
                    loaned_on = table.Column<DateOnly>(type: "date", nullable: false),
                    due_on = table.Column<DateOnly>(type: "date", nullable: false),
                    returned_on = table.Column<DateOnly>(type: "date", nullable: true),
                    lent_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    returned_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_reminder_on = table.Column<DateOnly>(type: "date", nullable: true),
                    reminders = table.Column<int>(type: "integer", nullable: false),
                    fine_minor = table.Column<long>(type: "bigint", nullable: true),
                    fine_note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    fine_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_library_loans", x => x.id);
                    table.ForeignKey(
                        name: "fk_library_loans_library_copies_copy_id",
                        column: x => x.copy_id,
                        principalTable: "library_copies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_library_loans_staff_profiles_staff_id",
                        column: x => x.staff_id,
                        principalTable: "staff_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_library_loans_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_library_loans_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_library_loans_terms_fine_term_id",
                        column: x => x.fine_term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "transport_stops",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    route_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    order = table.Column<int>(type: "integer", nullable: false),
                    pickup_time = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    drop_off_time = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transport_stops", x => x.id);
                    table.ForeignKey(
                        name: "fk_transport_stops_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_transport_stops_transport_routes_route_id",
                        column: x => x.route_id,
                        principalTable: "transport_routes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "bed_allocations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    bed_id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bed_allocations", x => x.id);
                    table.ForeignKey(
                        name: "fk_bed_allocations_hostel_beds_bed_id",
                        column: x => x.bed_id,
                        principalTable: "hostel_beds",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bed_allocations_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bed_allocations_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bed_allocations_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "transport_assignments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    student_id = table.Column<Guid>(type: "uuid", nullable: false),
                    term_id = table.Column<Guid>(type: "uuid", nullable: false),
                    route_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stop_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transport_assignments", x => x.id);
                    table.ForeignKey(
                        name: "fk_transport_assignments_students_student_id",
                        column: x => x.student_id,
                        principalTable: "students",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_transport_assignments_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_transport_assignments_terms_term_id",
                        column: x => x.term_id,
                        principalTable: "terms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_transport_assignments_transport_routes_route_id",
                        column: x => x.route_id,
                        principalTable: "transport_routes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_transport_assignments_transport_stops_stop_id",
                        column: x => x.stop_id,
                        principalTable: "transport_stops",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_school_expenses_payroll_run_id",
                table: "school_expenses",
                column: "payroll_run_id",
                unique: true,
                filter: "payroll_run_id is not null");

            migrationBuilder.CreateIndex(
                name: "ix_fee_items_managed_kind",
                table: "fee_items",
                columns: new[] { "tenant_id", "kind" },
                unique: true,
                filter: "kind <> 'Standard'");

            migrationBuilder.CreateIndex(
                name: "ix_bed_allocations_bed_id_term_id",
                table: "bed_allocations",
                columns: new[] { "bed_id", "term_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bed_allocations_student_id_term_id",
                table: "bed_allocations",
                columns: new[] { "student_id", "term_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bed_allocations_tenant_id",
                table: "bed_allocations",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_bed_allocations_term_id",
                table: "bed_allocations",
                column: "term_id");

            migrationBuilder.CreateIndex(
                name: "ix_exeat_requests_student_id",
                table: "exeat_requests",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "ix_exeat_requests_tenant_id_status_leave_at",
                table: "exeat_requests",
                columns: new[] { "tenant_id", "status", "leave_at" });

            migrationBuilder.CreateIndex(
                name: "ix_hostel_beds_room_id",
                table: "hostel_beds",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_hostel_beds_tenant_id",
                table: "hostel_beds",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_hostel_rooms_hostel_id",
                table: "hostel_rooms",
                column: "hostel_id");

            migrationBuilder.CreateIndex(
                name: "ix_hostel_rooms_tenant_id",
                table: "hostel_rooms",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_hostels_tenant_id_name",
                table: "hostels",
                columns: new[] { "tenant_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_library_books_tenant_id_title",
                table: "library_books",
                columns: new[] { "tenant_id", "title" });

            migrationBuilder.CreateIndex(
                name: "ix_library_copies_book_id",
                table: "library_copies",
                column: "book_id");

            migrationBuilder.CreateIndex(
                name: "ix_library_copies_tenant_id_accession_no",
                table: "library_copies",
                columns: new[] { "tenant_id", "accession_no" },
                unique: true,
                filter: "accession_no is not null");

            migrationBuilder.CreateIndex(
                name: "ix_library_loans_fine_term_id",
                table: "library_loans",
                column: "fine_term_id");

            migrationBuilder.CreateIndex(
                name: "ix_library_loans_open_copy",
                table: "library_loans",
                column: "copy_id",
                unique: true,
                filter: "returned_on is null");

            migrationBuilder.CreateIndex(
                name: "ix_library_loans_staff_id",
                table: "library_loans",
                column: "staff_id");

            migrationBuilder.CreateIndex(
                name: "ix_library_loans_student_id",
                table: "library_loans",
                column: "student_id");

            migrationBuilder.CreateIndex(
                name: "ix_library_loans_tenant_id_returned_on_due_on",
                table: "library_loans",
                columns: new[] { "tenant_id", "returned_on", "due_on" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_runs_tenant_id_year_month",
                table: "payroll_runs",
                columns: new[] { "tenant_id", "year", "month" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payslips_run_id_staff_id",
                table: "payslips",
                columns: new[] { "run_id", "staff_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payslips_staff_id",
                table: "payslips",
                column: "staff_id");

            migrationBuilder.CreateIndex(
                name: "ix_payslips_tenant_id",
                table: "payslips",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_school_buses_tenant_id",
                table: "school_buses",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_staff_salaries_staff_id",
                table: "staff_salaries",
                column: "staff_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_staff_salaries_tenant_id",
                table: "staff_salaries",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_transport_assignments_route_id_term_id",
                table: "transport_assignments",
                columns: new[] { "route_id", "term_id" });

            migrationBuilder.CreateIndex(
                name: "ix_transport_assignments_stop_id",
                table: "transport_assignments",
                column: "stop_id");

            migrationBuilder.CreateIndex(
                name: "ix_transport_assignments_student_id_term_id",
                table: "transport_assignments",
                columns: new[] { "student_id", "term_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_transport_assignments_tenant_id",
                table: "transport_assignments",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_transport_assignments_term_id",
                table: "transport_assignments",
                column: "term_id");

            migrationBuilder.CreateIndex(
                name: "ix_transport_routes_bus_id",
                table: "transport_routes",
                column: "bus_id");

            migrationBuilder.CreateIndex(
                name: "ix_transport_routes_tenant_id_name",
                table: "transport_routes",
                columns: new[] { "tenant_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_transport_stops_route_id_order",
                table: "transport_stops",
                columns: new[] { "route_id", "order" });

            migrationBuilder.CreateIndex(
                name: "ix_transport_stops_tenant_id",
                table: "transport_stops",
                column: "tenant_id");

            migrationBuilder.AddForeignKey(
                name: "fk_school_expenses_payroll_runs_payroll_run_id",
                table: "school_expenses",
                column: "payroll_run_id",
                principalTable: "payroll_runs",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_school_expenses_payroll_runs_payroll_run_id",
                table: "school_expenses");

            migrationBuilder.DropTable(
                name: "bed_allocations");

            migrationBuilder.DropTable(
                name: "exeat_requests");

            migrationBuilder.DropTable(
                name: "library_loans");

            migrationBuilder.DropTable(
                name: "payslips");

            migrationBuilder.DropTable(
                name: "staff_salaries");

            migrationBuilder.DropTable(
                name: "transport_assignments");

            migrationBuilder.DropTable(
                name: "hostel_beds");

            migrationBuilder.DropTable(
                name: "library_copies");

            migrationBuilder.DropTable(
                name: "payroll_runs");

            migrationBuilder.DropTable(
                name: "transport_stops");

            migrationBuilder.DropTable(
                name: "hostel_rooms");

            migrationBuilder.DropTable(
                name: "library_books");

            migrationBuilder.DropTable(
                name: "transport_routes");

            migrationBuilder.DropTable(
                name: "hostels");

            migrationBuilder.DropTable(
                name: "school_buses");

            migrationBuilder.DropIndex(
                name: "ix_school_expenses_payroll_run_id",
                table: "school_expenses");

            migrationBuilder.DropIndex(
                name: "ix_fee_items_managed_kind",
                table: "fee_items");

            migrationBuilder.DropColumn(
                name: "is_house_master",
                table: "staff_profiles");

            migrationBuilder.DropColumn(
                name: "is_librarian",
                table: "staff_profiles");

            migrationBuilder.DropColumn(
                name: "payroll_run_id",
                table: "school_expenses");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "fee_items");
        }
    }
}
