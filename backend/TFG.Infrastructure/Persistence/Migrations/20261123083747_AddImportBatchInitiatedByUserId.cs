using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddImportBatchInitiatedByUserId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "InitiatedByUserId",
                table: "ImportBatch",
                type: "uuid",
                nullable: true);

            // Se completa solo la nueva columna. La FK anterior protege la procedencia durante el cambio.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM public."ImportBatch" b
                        WHERE NOT EXISTS (
                            SELECT 1 FROM public."OrganizationMembership" m
                            JOIN public."AspNetUsers" u ON u."Id" = m."UserId"
                            WHERE m."Id" = b."InitiatedByMembershipId"
                              AND m."OrganizationId" = b."OrganizationId"
                        )
                    ) THEN
                        RAISE EXCEPTION 'Import batch initiators cannot be resolved.' USING ERRCODE = '23514';
                    END IF;
                END $$;

                UPDATE public."ImportBatch" b
                SET "InitiatedByUserId" = m."UserId"
                FROM public."OrganizationMembership" m
                WHERE m."Id" = b."InitiatedByMembershipId"
                  AND m."OrganizationId" = b."OrganizationId";

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM public."ImportBatch" b
                        WHERE b."InitiatedByUserId" IS NULL OR NOT EXISTS (
                            SELECT 1 FROM public."OrganizationMembership" m
                            JOIN public."AspNetUsers" u ON u."Id" = m."UserId"
                            WHERE m."Id" = b."InitiatedByMembershipId"
                              AND m."OrganizationId" = b."OrganizationId"
                              AND m."UserId" = b."InitiatedByUserId"
                        )
                    ) THEN
                        RAISE EXCEPTION 'Import batch initiators are inconsistent.' USING ERRCODE = '23514';
                    END IF;
                END $$;
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "InitiatedByUserId", table: "ImportBatch", type: "uuid", nullable: false,
                oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_OrganizationMembership_Initiator",
                table: "OrganizationMembership",
                columns: new[] { "Id", "OrganizationId", "UserId" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportBatch_InitiatedByMembershipId_OrganizationId_Initiate~",
                table: "ImportBatch",
                columns: new[] { "InitiatedByMembershipId", "OrganizationId", "InitiatedByUserId" });

            migrationBuilder.AddForeignKey(
                name: "FK_ImportBatch_Initiator",
                table: "ImportBatch",
                columns: new[] { "InitiatedByMembershipId", "OrganizationId", "InitiatedByUserId" },
                principalTable: "OrganizationMembership",
                principalColumns: new[] { "Id", "OrganizationId", "UserId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.DropForeignKey(
                name: "FK_ImportBatch_OrganizationMembership_InitiatedByMembershipId_~",
                table: "ImportBatch");
            migrationBuilder.DropIndex(
                name: "IX_ImportBatch_InitiatedByMembershipId_OrganizationId",
                table: "ImportBatch");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Se restablece la relación anterior antes de retirar la que incluye al usuario.
            migrationBuilder.AddForeignKey(
                name: "FK_ImportBatch_OrganizationMembership_InitiatedByMembershipId_~",
                table: "ImportBatch",
                columns: new[] { "InitiatedByMembershipId", "OrganizationId" },
                principalTable: "OrganizationMembership",
                principalColumns: new[] { "Id", "OrganizationId" },
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.DropForeignKey(
                name: "FK_ImportBatch_Initiator",
                table: "ImportBatch");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_OrganizationMembership_Initiator",
                table: "OrganizationMembership");

            migrationBuilder.DropIndex(
                name: "IX_ImportBatch_InitiatedByMembershipId_OrganizationId_Initiate~",
                table: "ImportBatch");

            migrationBuilder.DropColumn(
                name: "InitiatedByUserId",
                table: "ImportBatch");

            migrationBuilder.CreateIndex(
                name: "IX_ImportBatch_InitiatedByMembershipId_OrganizationId",
                table: "ImportBatch",
                columns: new[] { "InitiatedByMembershipId", "OrganizationId" });

        }
    }
}
