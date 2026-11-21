using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TransactionalInvoiceIssuance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_InvoiceSeries_Organization_Code",
                table: "InvoiceSeries");

            migrationBuilder.DropIndex(
                name: "IX_Invoice_OrganizationId",
                table: "Invoice");

            migrationBuilder.AddColumn<int>(
                name: "DocumentType",
                table: "InvoiceSeries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FiscalYear",
                table: "InvoiceSeries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WithholdingApplicationBaseCodeSnapshot",
                table: "InvoiceLine",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WithholdingRuleVersionNumberSnapshot",
                table: "InvoiceLine",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AmountPayable",
                table: "Invoice",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "DocumentTypeSnapshot",
                table: "Invoice",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "Invoice",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "InvoiceSeriesId",
                table: "Invoice",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "IssuedAt",
                table: "Invoice",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "Number",
                table: "Invoice",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SeriesCodeSnapshot",
                table: "Invoice",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SeriesFiscalYear",
                table: "Invoice",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "WithholdingAmount",
                table: "Invoice",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_InvoiceSeries_Id_OrganizationId",
                table: "InvoiceSeries",
                columns: new[] { "Id", "OrganizationId" });

            migrationBuilder.CreateTable(
                name: "AuditEvent",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventType = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    EntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DataJson = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEvent", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuditEvent_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceWithholdingBreakdown",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    RuleCodeSnapshot = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RuleDescriptionSnapshot = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RuleVersionNumberSnapshot = table.Column<int>(type: "integer", nullable: false),
                    ApplicationBaseCodeSnapshot = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    BaseAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    RatePercent = table.Column<decimal>(type: "numeric", nullable: false),
                    WithholdingAmount = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceWithholdingBreakdown", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceWithholdingBreakdown_Invoice_InvoiceId_OrganizationId",
                        columns: x => new { x.InvoiceId, x.OrganizationId },
                        principalTable: "Invoice",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OrganizationSubscription",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    PlanNameSnapshot = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    MonthlyInvoiceLimit = table.Column<int>(type: "integer", nullable: false),
                    FirstMonthInvoiceLimit = table.Column<int>(type: "integer", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ChangedByUserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrganizationSubscription", x => x.Id);
                    table.UniqueConstraint("AK_OrganizationSubscription_Id_OrganizationId", x => new { x.Id, x.OrganizationId });
                    table.CheckConstraint("CK_OrganizationSubscription_MonthlyLimit_Positive", "\"MonthlyInvoiceLimit\" > 0");
                    table.ForeignKey(
                        name: "FK_OrganizationSubscription_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_InvoiceSeries_Organization_Year_Type_Code",
                table: "InvoiceSeries",
                columns: new[] { "OrganizationId", "FiscalYear", "DocumentType", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoice_InvoiceSeriesId_OrganizationId",
                table: "Invoice",
                columns: new[] { "InvoiceSeriesId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_Invoice_OrganizationId_IssuedAt",
                table: "Invoice",
                columns: new[] { "OrganizationId", "IssuedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_Invoice_Organization_IdempotencyKey",
                table: "Invoice",
                columns: new[] { "OrganizationId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_Invoice_Organization_Series_Number",
                table: "Invoice",
                columns: new[] { "OrganizationId", "InvoiceSeriesId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvent_OrganizationId_OccurredAt",
                table: "AuditEvent",
                columns: new[] { "OrganizationId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceWithholdingBreakdown_InvoiceId_OrganizationId",
                table: "InvoiceWithholdingBreakdown",
                columns: new[] { "InvoiceId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceWithholdingBreakdown_OrganizationId_InvoiceId_RuleCo~",
                table: "InvoiceWithholdingBreakdown",
                columns: new[] { "OrganizationId", "InvoiceId", "RuleCodeSnapshot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationSubscription_OrganizationId_EndedAt",
                table: "OrganizationSubscription",
                columns: new[] { "OrganizationId", "EndedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_OrganizationSubscription_Active_Organization",
                table: "OrganizationSubscription",
                column: "OrganizationId",
                unique: true,
                filter: "\"EndedAt\" IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Invoice_InvoiceSeries_InvoiceSeriesId_OrganizationId",
                table: "Invoice",
                columns: new[] { "InvoiceSeriesId", "OrganizationId" },
                principalTable: "InvoiceSeries",
                principalColumns: new[] { "Id", "OrganizationId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddCheckConstraint(name: "CK_Invoice_IssuedSnapshot", table: "Invoice",
                sql: "(\"Status\" = 0 AND \"IssuedAt\" IS NULL AND \"InvoiceSeriesId\" IS NULL AND \"Number\" IS NULL AND \"IdempotencyKey\" IS NULL) OR (\"Status\" = 1 AND \"IssuedAt\" IS NOT NULL AND \"InvoiceSeriesId\" IS NOT NULL AND \"SeriesFiscalYear\" IS NOT NULL AND \"SeriesCodeSnapshot\" IS NOT NULL AND \"DocumentTypeSnapshot\" IS NOT NULL AND \"Number\" IS NOT NULL AND \"Number\" > 0 AND \"IdempotencyKey\" IS NOT NULL)");
            migrationBuilder.AddCheckConstraint(name: "CK_Invoice_Status", table: "Invoice", sql: "\"Status\" IN (0, 1)");
            migrationBuilder.Sql("UPDATE public.\"Invoice\" SET \"AmountPayable\" = \"TotalAmount\" WHERE \"Status\" = 0;");
            migrationBuilder.Sql(
                """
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

                CREATE OR REPLACE FUNCTION public.tfg_guard_invoice_series_update() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."OrganizationId" <> OLD."OrganizationId" OR NEW."InitialNumber" <> OLD."InitialNumber" THEN
                        RAISE EXCEPTION 'Invoice series organization and initial counter are immutable.' USING ERRCODE = '23514';
                    END IF;
                    IF NEW."NextNumber" < OLD."NextNumber" OR NEW."NextNumber"::numeric > OLD."NextNumber"::numeric + 1 THEN
                        RAISE EXCEPTION 'The invoice series counter can only advance by one.' USING ERRCODE = '23514';
                    END IF;
                    IF OLD."NextNumber" <> OLD."InitialNumber" AND (NEW."Code" <> OLD."Code" OR NEW."FiscalYear" IS DISTINCT FROM OLD."FiscalYear" OR NEW."DocumentType" IS DISTINCT FROM OLD."DocumentType") THEN
                        RAISE EXCEPTION 'A series identity cannot change after reservation.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END; $$;

                CREATE FUNCTION public.tfg_guard_audit_event_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Audit events are append-only.' USING ERRCODE = '42501';
                END; $$;
                CREATE FUNCTION public.tfg_guard_subscription_history() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' OR OLD."EndedAt" IS NOT NULL
                       OR NEW."Id" <> OLD."Id" OR NEW."OrganizationId" <> OLD."OrganizationId"
                       OR NEW."PlanCode" <> OLD."PlanCode" OR NEW."PlanNameSnapshot" <> OLD."PlanNameSnapshot"
                       OR NEW."MonthlyInvoiceLimit" <> OLD."MonthlyInvoiceLimit"
                       OR NEW."FirstMonthInvoiceLimit" IS DISTINCT FROM OLD."FirstMonthInvoiceLimit"
                       OR NEW."StartedAt" <> OLD."StartedAt" OR NEW."ChangedByUserId" <> OLD."ChangedByUserId"
                       OR NEW."EndedAt" IS NULL THEN
                        RAISE EXCEPTION 'Subscription history is immutable except for closing an active assignment.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END; $$;
                REVOKE ALL ON FUNCTION public.tfg_guard_audit_event_append_only() FROM PUBLIC;
                REVOKE ALL ON FUNCTION public.tfg_guard_subscription_history() FROM PUBLIC;
                CREATE TRIGGER "TR_AuditEvent_AppendOnly" BEFORE UPDATE OR DELETE ON public."AuditEvent" FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_audit_event_append_only();
                CREATE TRIGGER "TR_OrganizationSubscription_History" BEFORE UPDATE OR DELETE ON public."OrganizationSubscription" FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_subscription_history();

                ALTER TABLE public."InvoiceWithholdingBreakdown" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceWithholdingBreakdown" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."OrganizationSubscription" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."OrganizationSubscription" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."AuditEvent" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."AuditEvent" FORCE ROW LEVEL SECURITY;

                CREATE POLICY "P_InvoiceWithholdingBreakdown_Owner" ON public."InvoiceWithholdingBreakdown" FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_InvoiceWithholdingBreakdown_Runtime" ON public."InvoiceWithholdingBreakdown" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);
                CREATE POLICY "P_OrganizationSubscription_Owner" ON public."OrganizationSubscription" FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_OrganizationSubscription_Runtime" ON public."OrganizationSubscription" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);
                CREATE POLICY "P_AuditEvent_Owner" ON public."AuditEvent" FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_AuditEvent_Runtime" ON public."AuditEvent" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "TR_OrganizationSubscription_History" ON public."OrganizationSubscription";
                DROP TRIGGER "TR_AuditEvent_AppendOnly" ON public."AuditEvent";
                DROP FUNCTION public.tfg_guard_subscription_history();
                DROP FUNCTION public.tfg_guard_audit_event_append_only();
                DROP POLICY "P_AuditEvent_Runtime" ON public."AuditEvent";
                DROP POLICY "P_AuditEvent_Owner" ON public."AuditEvent";
                DROP POLICY "P_OrganizationSubscription_Runtime" ON public."OrganizationSubscription";
                DROP POLICY "P_OrganizationSubscription_Owner" ON public."OrganizationSubscription";
                DROP POLICY "P_InvoiceWithholdingBreakdown_Runtime" ON public."InvoiceWithholdingBreakdown";
                DROP POLICY "P_InvoiceWithholdingBreakdown_Owner" ON public."InvoiceWithholdingBreakdown";
                ALTER TABLE public."AuditEvent" NO FORCE ROW LEVEL SECURITY; ALTER TABLE public."AuditEvent" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."OrganizationSubscription" NO FORCE ROW LEVEL SECURITY; ALTER TABLE public."OrganizationSubscription" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceWithholdingBreakdown" NO FORCE ROW LEVEL SECURITY; ALTER TABLE public."InvoiceWithholdingBreakdown" DISABLE ROW LEVEL SECURITY;
                CREATE OR REPLACE FUNCTION public.tfg_guard_invoice_draft_update() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."Status" <> 0 THEN RAISE EXCEPTION 'Only draft invoices can be changed.' USING ERRCODE = '23514'; END IF;
                    IF NEW."Status" <> 0 OR NEW."OrganizationId" <> OLD."OrganizationId" THEN RAISE EXCEPTION 'Draft invoices cannot be issued or moved between organizations.' USING ERRCODE = '23514'; END IF;
                    RETURN NEW;
                END; $$;
                CREATE OR REPLACE FUNCTION public.tfg_guard_invoice_series_update() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW."OrganizationId" <> OLD."OrganizationId" OR NEW."InitialNumber" <> OLD."InitialNumber" THEN RAISE EXCEPTION 'Invoice series organization and initial counter are immutable.' USING ERRCODE = '23514'; END IF;
                    IF NEW."NextNumber" < OLD."NextNumber" OR NEW."NextNumber"::numeric > OLD."NextNumber"::numeric + 1 THEN RAISE EXCEPTION 'The invoice series counter can only advance by one.' USING ERRCODE = '23514'; END IF;
                    IF OLD."NextNumber" <> OLD."InitialNumber" AND NEW."Code" <> OLD."Code" THEN RAISE EXCEPTION 'The series code cannot change after a number has been reserved.' USING ERRCODE = '23514'; END IF;
                    RETURN NEW;
                END; $$;
                """);
            migrationBuilder.DropCheckConstraint(name: "CK_Invoice_IssuedSnapshot", table: "Invoice");
            migrationBuilder.DropCheckConstraint(name: "CK_Invoice_Status", table: "Invoice");
            migrationBuilder.DropForeignKey(
                name: "FK_Invoice_InvoiceSeries_InvoiceSeriesId_OrganizationId",
                table: "Invoice");

            migrationBuilder.DropTable(
                name: "AuditEvent");

            migrationBuilder.DropTable(
                name: "InvoiceWithholdingBreakdown");

            migrationBuilder.DropTable(
                name: "OrganizationSubscription");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_InvoiceSeries_Id_OrganizationId",
                table: "InvoiceSeries");

            migrationBuilder.DropIndex(
                name: "UX_InvoiceSeries_Organization_Year_Type_Code",
                table: "InvoiceSeries");

            migrationBuilder.DropIndex(
                name: "IX_Invoice_InvoiceSeriesId_OrganizationId",
                table: "Invoice");

            migrationBuilder.DropIndex(
                name: "IX_Invoice_OrganizationId_IssuedAt",
                table: "Invoice");

            migrationBuilder.DropIndex(
                name: "UX_Invoice_Organization_IdempotencyKey",
                table: "Invoice");

            migrationBuilder.DropIndex(
                name: "UX_Invoice_Organization_Series_Number",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "DocumentType",
                table: "InvoiceSeries");

            migrationBuilder.DropColumn(
                name: "FiscalYear",
                table: "InvoiceSeries");

            migrationBuilder.DropColumn(
                name: "WithholdingApplicationBaseCodeSnapshot",
                table: "InvoiceLine");

            migrationBuilder.DropColumn(
                name: "WithholdingRuleVersionNumberSnapshot",
                table: "InvoiceLine");

            migrationBuilder.DropColumn(
                name: "AmountPayable",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "DocumentTypeSnapshot",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "InvoiceSeriesId",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "IssuedAt",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "Number",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "SeriesCodeSnapshot",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "SeriesFiscalYear",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "WithholdingAmount",
                table: "Invoice");

            migrationBuilder.CreateIndex(
                name: "UX_InvoiceSeries_Organization_Code",
                table: "InvoiceSeries",
                columns: new[] { "OrganizationId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoice_OrganizationId",
                table: "Invoice",
                column: "OrganizationId");
        }
    }
}
