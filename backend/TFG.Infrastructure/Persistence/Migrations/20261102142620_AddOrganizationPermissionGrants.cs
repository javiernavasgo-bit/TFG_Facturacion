using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrganizationPermissionGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_OrganizationMembership_Id_OrganizationId",
                table: "OrganizationMembership",
                columns: new[] { "Id", "OrganizationId" });

            migrationBuilder.CreateTable(
                name: "OrganizationPermissionGrant",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationMembershipId = table.Column<Guid>(type: "uuid", nullable: false),
                    Permission = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationPermissionGrant", x => x.Id);
                    table.CheckConstraint("CK_OrganizationPermissionGrant_Permission", "\"Permission\" IN ('ManageClients', 'ManageProducts', 'ImportInvoices')");
                    table.ForeignKey(
                        name: "FK_OrganizationPermissionGrant_OrganizationMembership_Organiza~",
                        columns: x => new { x.OrganizationMembershipId, x.OrganizationId },
                        principalTable: "OrganizationMembership",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationPermissionGrant_OrganizationId_OrganizationMemb~",
                table: "OrganizationPermissionGrant",
                columns: new[] { "OrganizationId", "OrganizationMembershipId", "Permission" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationPermissionGrant_OrganizationMembershipId_Organi~",
                table: "OrganizationPermissionGrant",
                columns: new[] { "OrganizationMembershipId", "OrganizationId" });

            migrationBuilder.Sql(
                """
                ALTER TABLE public."OrganizationPermissionGrant"
                    ENABLE ROW LEVEL SECURITY;

                CREATE POLICY "P_OrganizationPermissionGrant_Owner"
                ON public."OrganizationPermissionGrant"
                FOR ALL
                TO tfg_owner
                USING (true)
                WITH CHECK (true);

                CREATE POLICY "P_OrganizationPermissionGrant_Select"
                ON public."OrganizationPermissionGrant"
                FOR SELECT
                TO tfg_runtime
                USING (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                CREATE POLICY "P_OrganizationPermissionGrant_Insert"
                ON public."OrganizationPermissionGrant"
                FOR INSERT
                TO tfg_runtime
                WITH CHECK (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                CREATE POLICY "P_OrganizationPermissionGrant_Delete"
                ON public."OrganizationPermissionGrant"
                FOR DELETE
                TO tfg_runtime
                USING (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                ALTER TABLE public."OrganizationPermissionGrant"
                    FORCE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrganizationPermissionGrant");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_OrganizationMembership_Id_OrganizationId",
                table: "OrganizationMembership");
        }
    }
}
