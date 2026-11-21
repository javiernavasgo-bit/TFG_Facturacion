using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InvoiceRectificationAndCancellation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DocumentType",
                table: "Invoice",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "RelatedInvoiceId",
                table: "Invoice",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InvoiceRelation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginalInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CorrectiveInvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    RelationType = table.Column<int>(type: "integer", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceRelation", x => x.Id);
                    table.CheckConstraint("CK_InvoiceRelation_TypeAndTarget", "(\"RelationType\" = 0 AND \"CorrectiveInvoiceId\" IS NULL) OR (\"RelationType\" = 1 AND \"CorrectiveInvoiceId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_InvoiceRelation_Invoice_CorrectiveInvoiceId_OrganizationId",
                        columns: x => new { x.CorrectiveInvoiceId, x.OrganizationId },
                        principalTable: "Invoice",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceRelation_Invoice_OriginalInvoiceId_OrganizationId",
                        columns: x => new { x.OriginalInvoiceId, x.OrganizationId },
                        principalTable: "Invoice",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InvoiceRelation_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Invoice_RelatedInvoiceId_OrganizationId",
                table: "Invoice",
                columns: new[] { "RelatedInvoiceId", "OrganizationId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoice_DocumentTypeAndRelatedInvoice",
                table: "Invoice",
                sql: "(\"DocumentType\" = 0 AND \"RelatedInvoiceId\" IS NULL) OR (\"DocumentType\" = 1 AND \"RelatedInvoiceId\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoice_IssuedTypeSnapshot",
                table: "Invoice",
                sql: "(\"Status\" = 0 AND \"DocumentTypeSnapshot\" IS NULL) OR (\"Status\" = 1 AND \"DocumentTypeSnapshot\" = CASE \"DocumentType\" WHEN 0 THEN 'Ordinary' WHEN 1 THEN 'Rectifying' END)");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceRelation_CorrectiveInvoiceId_OrganizationId",
                table: "InvoiceRelation",
                columns: new[] { "CorrectiveInvoiceId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceRelation_OriginalInvoiceId_OrganizationId",
                table: "InvoiceRelation",
                columns: new[] { "OriginalInvoiceId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "UX_InvoiceRelation_Cancellation_Original",
                table: "InvoiceRelation",
                columns: new[] { "OrganizationId", "OriginalInvoiceId" },
                unique: true,
                filter: "\"RelationType\" = 0");

            migrationBuilder.CreateIndex(
                name: "UX_InvoiceRelation_CorrectiveInvoice",
                table: "InvoiceRelation",
                columns: new[] { "OrganizationId", "CorrectiveInvoiceId" },
                unique: true,
                filter: "\"CorrectiveInvoiceId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_InvoiceRelation_Organization_IdempotencyKey",
                table: "InvoiceRelation",
                columns: new[] { "OrganizationId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Invoice_Invoice_RelatedInvoiceId_OrganizationId",
                table: "Invoice",
                columns: new[] { "RelatedInvoiceId", "OrganizationId" },
                principalTable: "Invoice",
                principalColumns: new[] { "Id", "OrganizationId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION public.tfg_guard_invoice_draft_update() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."Status" <> 0 THEN RAISE EXCEPTION 'Issued invoices are immutable.' USING ERRCODE = '23514'; END IF;
                    IF NEW."OrganizationId" <> OLD."OrganizationId"
                       OR NEW."DocumentType" <> OLD."DocumentType"
                       OR NEW."RelatedInvoiceId" IS DISTINCT FROM OLD."RelatedInvoiceId" THEN
                        RAISE EXCEPTION 'Invoice tenant and document relationship are immutable.' USING ERRCODE = '23514';
                    END IF;
                    IF NEW."Status" NOT IN (0, 1) THEN RAISE EXCEPTION 'Invalid invoice transition.' USING ERRCODE = '23514'; END IF;
                    IF NEW."Status" = 1 AND (NEW."IssuedAt" IS NULL OR NEW."InvoiceSeriesId" IS NULL OR NEW."Number" IS NULL
                       OR NEW."IdempotencyKey" IS NULL OR NEW."DocumentTypeSnapshot" IS NULL) THEN
                        RAISE EXCEPTION 'Issued invoices require complete issuance data.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END; $$;

                CREATE FUNCTION public.tfg_guard_invoice_relation_insert() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE source_status integer; corrective_status integer; corrective_type integer; corrective_source uuid;
                BEGIN
                    SELECT "Status" INTO source_status FROM public."Invoice"
                    WHERE "Id" = NEW."OriginalInvoiceId" AND "OrganizationId" = NEW."OrganizationId";
                    IF source_status IS DISTINCT FROM 1 THEN
                        RAISE EXCEPTION 'Invoice relations require an issued original.' USING ERRCODE = '23514';
                    END IF;
                    IF EXISTS (SELECT 1 FROM public."InvoiceRelation" r WHERE r."OrganizationId" = NEW."OrganizationId"
                        AND r."OriginalInvoiceId" = NEW."OriginalInvoiceId" AND r."RelationType" = 0)
                       AND NEW."RelationType" = 1 THEN
                        RAISE EXCEPTION 'A cancelled invoice cannot be rectified.' USING ERRCODE = '23514';
                    END IF;
                    IF NEW."RelationType" = 1 THEN
                        SELECT "Status", "DocumentType", "RelatedInvoiceId" INTO corrective_status, corrective_type, corrective_source
                        FROM public."Invoice" WHERE "Id" = NEW."CorrectiveInvoiceId" AND "OrganizationId" = NEW."OrganizationId";
                        IF corrective_status IS NULL OR corrective_type <> 1 OR corrective_source <> NEW."OriginalInvoiceId" THEN
                            RAISE EXCEPTION 'Rectification relation does not match its corrective invoice.' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN NEW;
                END; $$;

                CREATE FUNCTION public.tfg_guard_invoice_relation_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Invoice relations are append-only.' USING ERRCODE = '42501';
                END; $$;
                REVOKE ALL ON FUNCTION public.tfg_guard_invoice_relation_insert() FROM PUBLIC;
                REVOKE ALL ON FUNCTION public.tfg_guard_invoice_relation_append_only() FROM PUBLIC;
                CREATE TRIGGER "TR_InvoiceRelation_ValidateInsert" BEFORE INSERT ON public."InvoiceRelation"
                    FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_invoice_relation_insert();
                CREATE TRIGGER "TR_InvoiceRelation_AppendOnly" BEFORE UPDATE OR DELETE ON public."InvoiceRelation"
                    FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_invoice_relation_append_only();

                ALTER TABLE public."InvoiceRelation" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceRelation" FORCE ROW LEVEL SECURITY;
                CREATE POLICY "P_InvoiceRelation_Owner" ON public."InvoiceRelation" FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_InvoiceRelation_Runtime" ON public."InvoiceRelation" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TRIGGER "TR_InvoiceRelation_AppendOnly" ON public."InvoiceRelation";
                DROP TRIGGER "TR_InvoiceRelation_ValidateInsert" ON public."InvoiceRelation";
                DROP FUNCTION public.tfg_guard_invoice_relation_append_only();
                DROP FUNCTION public.tfg_guard_invoice_relation_insert();
                DROP POLICY "P_InvoiceRelation_Runtime" ON public."InvoiceRelation";
                DROP POLICY "P_InvoiceRelation_Owner" ON public."InvoiceRelation";
                ALTER TABLE public."InvoiceRelation" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceRelation" DISABLE ROW LEVEL SECURITY;
                CREATE OR REPLACE FUNCTION public.tfg_guard_invoice_draft_update() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."Status" <> 0 THEN RAISE EXCEPTION 'Issued invoices are immutable.' USING ERRCODE = '23514'; END IF;
                    IF NEW."OrganizationId" <> OLD."OrganizationId" THEN RAISE EXCEPTION 'Invoice organization is immutable.' USING ERRCODE = '23514'; END IF;
                    IF NEW."Status" NOT IN (0, 1) THEN RAISE EXCEPTION 'Invalid invoice transition.' USING ERRCODE = '23514'; END IF;
                    IF NEW."Status" = 1 AND (NEW."IssuedAt" IS NULL OR NEW."InvoiceSeriesId" IS NULL OR NEW."Number" IS NULL OR NEW."IdempotencyKey" IS NULL) THEN
                        RAISE EXCEPTION 'Issued invoices require complete issuance data.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END; $$;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_Invoice_Invoice_RelatedInvoiceId_OrganizationId",
                table: "Invoice");

            migrationBuilder.DropTable(
                name: "InvoiceRelation");

            migrationBuilder.DropIndex(
                name: "IX_Invoice_RelatedInvoiceId_OrganizationId",
                table: "Invoice");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoice_DocumentTypeAndRelatedInvoice",
                table: "Invoice");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoice_IssuedTypeSnapshot",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "DocumentType",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "RelatedInvoiceId",
                table: "Invoice");
        }
    }
}
