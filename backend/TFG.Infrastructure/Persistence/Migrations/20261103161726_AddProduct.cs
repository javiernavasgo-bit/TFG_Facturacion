using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProduct : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Product",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Product", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Product_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_Product_Organization_Code",
                table: "Product",
                columns: new[] { "OrganizationId", "Code" },
                unique: true);

            migrationBuilder.Sql(
                """
                ALTER TABLE public."Product" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."Product" FORCE ROW LEVEL SECURITY;

                CREATE POLICY "P_Product_Owner"
                ON public."Product"
                FOR ALL TO tfg_owner
                USING (true) WITH CHECK (true);

                CREATE POLICY "P_Product_Select"
                ON public."Product"
                FOR SELECT TO tfg_runtime
                USING (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                CREATE POLICY "P_Product_Insert"
                ON public."Product"
                FOR INSERT TO tfg_runtime
                WITH CHECK (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                CREATE POLICY "P_Product_Update"
                ON public."Product"
                FOR UPDATE TO tfg_runtime
                USING (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                )
                WITH CHECK (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP POLICY "P_Product_Update" ON public."Product";
                DROP POLICY "P_Product_Insert" ON public."Product";
                DROP POLICY "P_Product_Select" ON public."Product";
                DROP POLICY "P_Product_Owner" ON public."Product";
                ALTER TABLE public."Product" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."Product" DISABLE ROW LEVEL SECURITY;
                """);
            migrationBuilder.DropTable(
                name: "Product");
        }
    }
}
