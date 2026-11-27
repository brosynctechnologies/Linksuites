using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NetTopologySuite.Geometries;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PropertyWave4 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "project_id",
                table: "listings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tour_id",
                table: "listings",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tour_provider",
                table: "listings",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "video_id",
                table: "listings",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "video_provider",
                table: "listings",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "listing_id",
                table: "enquiries",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "project_id",
                table: "enquiries",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "development_projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    slug = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    address = table.Column<string>(type: "text", nullable: false),
                    point = table.Column<Point>(type: "geography (point, 4326)", nullable: true),
                    stage = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    currency = table.Column<string>(type: "text", nullable: false),
                    phases = table.Column<string>(type: "jsonb", nullable: false),
                    house_types = table.Column<string>(type: "jsonb", nullable: false),
                    payment_plans = table.Column<string>(type: "jsonb", nullable: false),
                    brochure_key = table.Column<string>(type: "text", nullable: true),
                    brochure_url = table.Column<string>(type: "text", nullable: true),
                    brochure_file_name = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    moderation_note = table.Column<string>(type: "text", nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_development_projects", x => x.id);
                    table.ForeignKey(
                        name: "fk_development_projects_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "project_media",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    original_key = table.Column<string>(type: "text", nullable: false),
                    file_name = table.Column<string>(type: "text", nullable: false),
                    caption = table.Column<string>(type: "text", nullable: true),
                    thumb_url = table.Column<string>(type: "text", nullable: true),
                    card_url = table.Column<string>(type: "text", nullable: true),
                    full_url = table.Column<string>(type: "text", nullable: true),
                    width = table.Column<int>(type: "integer", nullable: false),
                    height = table.Column<int>(type: "integer", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    error = table.Column<string>(type: "text", nullable: true),
                    claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_media", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_media_development_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "development_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_project_media_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_listings_project_id_status",
                table: "listings",
                columns: new[] { "project_id", "status" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_enquiries_subject",
                table: "enquiries",
                sql: "(listing_id IS NULL) <> (project_id IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_development_projects_status_location_id",
                table: "development_projects",
                columns: new[] { "status", "location_id" });

            migrationBuilder.CreateIndex(
                name: "ix_development_projects_tenant_id_slug",
                table: "development_projects",
                columns: new[] { "tenant_id", "slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_project_media_project_id_position",
                table: "project_media",
                columns: new[] { "project_id", "position" });

            migrationBuilder.CreateIndex(
                name: "ix_project_media_status_created_at",
                table: "project_media",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_project_media_tenant_id",
                table: "project_media",
                column: "tenant_id");

            migrationBuilder.AddForeignKey(
                name: "fk_listings_development_projects_project_id",
                table: "listings",
                column: "project_id",
                principalTable: "development_projects",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.Sql(PlansSql);
        }

        /// <summary>
        /// Plans are seeded insert-only, so the existing PropertyLink plans get the <c>projects</c> limit here (when missing): 0 on plans
        /// without paid stats (free), 10 on plans with unlimited listings (Agency), 1 on the other paid plans (Pro), with the matching
        /// feature line. Subscriptions keep a snapshot of their plan's limits, so a snapshot without the key gets it the same way.
        /// Safe to run more than once.
        /// </summary>
        public const string PlansSql = """
            UPDATE plans SET limits = limits || jsonb_build_object('projects',
                CASE WHEN COALESCE((limits->>'listing_stats')::bigint, 0) = 0 THEN 0
                     WHEN COALESCE((limits->>'listings')::bigint, 0) < 0 THEN 10 ELSE 1 END)
            WHERE product = 'property' AND NOT (limits ? 'projects');
            UPDATE plans SET features = array_append(features, '1 developer project page')
            WHERE product = 'property' AND COALESCE((limits->>'projects')::bigint, 0) = 1 AND NOT ('1 developer project page' = ANY (features));
            UPDATE plans SET features = array_append(features, 'Up to 10 developer project pages')
            WHERE product = 'property' AND COALESCE((limits->>'projects')::bigint, 0) = 10 AND NOT ('Up to 10 developer project pages' = ANY (features));
            UPDATE subscriptions s SET limits = s.limits || jsonb_build_object('projects',
                CASE WHEN COALESCE((s.limits->>'listing_stats')::bigint, 0) = 0 THEN 0
                     WHEN COALESCE((s.limits->>'listings')::bigint, 0) < 0 THEN 10 ELSE 1 END)
            FROM plans p
            WHERE p.id = s.plan_id AND p.product = 'property' AND s.limits IS NOT NULL AND NOT (s.limits ? 'projects');
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Project leads have no listing; they can't survive listing_id becoming required again.
            migrationBuilder.Sql("DELETE FROM enquiries WHERE listing_id IS NULL;");

            migrationBuilder.DropForeignKey(
                name: "fk_listings_development_projects_project_id",
                table: "listings");

            migrationBuilder.DropTable(
                name: "project_media");

            migrationBuilder.DropTable(
                name: "development_projects");

            migrationBuilder.DropIndex(
                name: "ix_listings_project_id_status",
                table: "listings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_enquiries_subject",
                table: "enquiries");

            migrationBuilder.DropColumn(
                name: "project_id",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "tour_id",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "tour_provider",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "video_id",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "video_provider",
                table: "listings");

            migrationBuilder.DropColumn(
                name: "project_id",
                table: "enquiries");

            migrationBuilder.AlterColumn<Guid>(
                name: "listing_id",
                table: "enquiries",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
