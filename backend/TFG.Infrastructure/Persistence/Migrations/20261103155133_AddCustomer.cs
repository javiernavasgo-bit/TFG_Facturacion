using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Customer",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TaxId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    FiscalAddress = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    PostalCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Province = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CountryCode = table.Column<string>(type: "character(2)", nullable: true),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Customer", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Customer_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_Customer_Organization_Code",
                table: "Customer",
                columns: new[] { "OrganizationId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_Customer_Organization_TaxId",
                table: "Customer",
                columns: new[] { "OrganizationId", "TaxId" },
                unique: true);

            migrationBuilder.Sql(
                """
                ALTER TABLE public."Customer" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."Customer" FORCE ROW LEVEL SECURITY;

                CREATE POLICY "P_Customer_Owner"
                ON public."Customer"
                FOR ALL TO tfg_owner
                USING (true) WITH CHECK (true);

                CREATE POLICY "P_Customer_Select"
                ON public."Customer"
                FOR SELECT TO tfg_runtime
                USING (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                CREATE POLICY "P_Customer_Insert"
                ON public."Customer"
                FOR INSERT TO tfg_runtime
                WITH CHECK (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                CREATE POLICY "P_Customer_Update"
                ON public."Customer"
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
                DROP POLICY "P_Customer_Update" ON public."Customer";
                DROP POLICY "P_Customer_Insert" ON public."Customer";
                DROP POLICY "P_Customer_Select" ON public."Customer";
                DROP POLICY "P_Customer_Owner" ON public."Customer";
                ALTER TABLE public."Customer" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."Customer" DISABLE ROW LEVEL SECURITY;
                """);
            migrationBuilder.DropTable(
                name: "Customer");
        }
    }
}
