using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Saas.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Wave4Branches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "branch_groups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    product = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    head_tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_branch_groups", x => x.id);
                    table.ForeignKey(
                        name: "fk_branch_groups_tenants_head_tenant_id",
                        column: x => x.head_tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_branch_groups_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "branch_group_members",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    added_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_branch_group_members", x => x.id);
                    table.ForeignKey(
                        name: "fk_branch_group_members_branch_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "branch_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_branch_group_members_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_branch_group_members_group_id",
                table: "branch_group_members",
                column: "group_id");

            migrationBuilder.CreateIndex(
                name: "ix_branch_group_members_tenant_id",
                table: "branch_group_members",
                column: "tenant_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_branch_groups_head_tenant_id",
                table: "branch_groups",
                column: "head_tenant_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_branch_groups_owner_user_id",
                table: "branch_groups",
                column: "owner_user_id");

            migrationBuilder.Sql(PlansSql);
        }

        /// <summary>
        /// Plans are seeded insert-only, so the existing SchoolLink and CareLink plans get the <c>branches</c> limit here (when missing): 10 on
        /// the top plan of each (the one that removes the product's branding: school Premium, care Hospital), 0 on the others, with the
        /// feature line on the top plans. Subscriptions keep a snapshot of their plan's limits, so a snapshot without the key gets it the
        /// same way. Safe to run more than once.
        /// </summary>
        public const string PlansSql = """
            UPDATE plans SET limits = limits || jsonb_build_object('branches',
                CASE WHEN COALESCE((limits->>'remove_branding')::bigint, 0) = 1 THEN 10 ELSE 0 END)
            WHERE product IN ('school', 'care') AND NOT (limits ? 'branches');
            UPDATE plans SET features = array_append(features, 'Up to 10 branches with a group dashboard')
            WHERE product IN ('school', 'care') AND COALESCE((limits->>'branches')::bigint, 0) = 10
              AND NOT ('Up to 10 branches with a group dashboard' = ANY (features));
            UPDATE subscriptions s SET limits = s.limits || jsonb_build_object('branches',
                CASE WHEN COALESCE((s.limits->>'remove_branding')::bigint, 0) = 1 THEN 10 ELSE 0 END)
            FROM plans p
            WHERE p.id = s.plan_id AND p.product IN ('school', 'care') AND s.limits IS NOT NULL AND NOT (s.limits ? 'branches');
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "branch_group_members");

            migrationBuilder.DropTable(
                name: "branch_groups");
        }
    }
}
