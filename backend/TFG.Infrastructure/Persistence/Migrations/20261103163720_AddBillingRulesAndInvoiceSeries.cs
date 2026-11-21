using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBillingRulesAndInvoiceSeries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BillingRuleVersion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionNumber = table.Column<int>(type: "integer", nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    EffectiveTo = table.Column<DateOnly>(type: "date", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingRuleVersion", x => x.Id);
                    table.UniqueConstraint("AK_BillingRuleVersion_Id_OrganizationId", x => new { x.Id, x.OrganizationId });
                    table.ForeignKey(
                        name: "FK_BillingRuleVersion_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceSeries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    InitialNumber = table.Column<long>(type: "bigint", nullable: false),
                    NextNumber = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceSeries", x => x.Id);
                    table.CheckConstraint("CK_InvoiceSeries_NextNumber_NotBeforeInitial", "\"NextNumber\" >= \"InitialNumber\"");
                    table.ForeignKey(
                        name: "FK_InvoiceSeries_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExemptionReason",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BillingRuleVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExemptionReason", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExemptionReason_BillingRuleVersion_BillingRuleVersionId_Org~",
                        columns: x => new { x.BillingRuleVersionId, x.OrganizationId },
                        principalTable: "BillingRuleVersion",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VatRule",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BillingRuleVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RatePercent = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VatRule", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VatRule_BillingRuleVersion_BillingRuleVersionId_Organizatio~",
                        columns: x => new { x.BillingRuleVersionId, x.OrganizationId },
                        principalTable: "BillingRuleVersion",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WithholdingRule",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    BillingRuleVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RatePercent = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: false),
                    ApplicationBaseCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WithholdingRule", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WithholdingRule_BillingRuleVersion_BillingRuleVersionId_Org~",
                        columns: x => new { x.BillingRuleVersionId, x.OrganizationId },
                        principalTable: "BillingRuleVersion",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_BillingRuleVersion_Organization_Version",
                table: "BillingRuleVersion",
                columns: new[] { "OrganizationId", "VersionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExemptionReason_BillingRuleVersionId_OrganizationId",
                table: "ExemptionReason",
                columns: new[] { "BillingRuleVersionId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "UX_ExemptionReason_Organization_Version_Code",
                table: "ExemptionReason",
                columns: new[] { "OrganizationId", "BillingRuleVersionId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_InvoiceSeries_Organization_Code",
                table: "InvoiceSeries",
                columns: new[] { "OrganizationId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VatRule_BillingRuleVersionId_OrganizationId",
                table: "VatRule",
                columns: new[] { "BillingRuleVersionId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "UX_VatRule_Organization_Version_Code",
                table: "VatRule",
                columns: new[] { "OrganizationId", "BillingRuleVersionId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WithholdingRule_BillingRuleVersionId_OrganizationId",
                table: "WithholdingRule",
                columns: new[] { "BillingRuleVersionId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "UX_WithholdingRule_Organization_Version_Code",
                table: "WithholdingRule",
                columns: new[] { "OrganizationId", "BillingRuleVersionId", "Code" },
                unique: true);

            migrationBuilder.Sql(
                """
                CREATE FUNCTION public.tfg_guard_billing_rule_version_update()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF OLD."IsLocked" THEN
                        RAISE EXCEPTION 'A used billing rule version is immutable.'
                            USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $$;

                CREATE FUNCTION public.tfg_guard_billing_rule_child()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    version_id uuid;
                    organization_id uuid;
                    version_locked boolean;
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        version_id := OLD."BillingRuleVersionId";
                        organization_id := OLD."OrganizationId";
                    ELSE
                        version_id := NEW."BillingRuleVersionId";
                        organization_id := NEW."OrganizationId";
                    END IF;

                    SELECT "IsLocked" INTO version_locked
                    FROM public."BillingRuleVersion"
                    WHERE "Id" = version_id AND "OrganizationId" = organization_id
                    FOR UPDATE;

                    IF version_locked THEN
                        RAISE EXCEPTION 'Rules of a used billing rule version are immutable.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF TG_OP = 'DELETE' THEN
                        RETURN OLD;
                    END IF;
                    RETURN NEW;
                END;
                $$;

                CREATE FUNCTION public.tfg_guard_invoice_series_update()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    IF NEW."OrganizationId" <> OLD."OrganizationId"
                       OR NEW."InitialNumber" <> OLD."InitialNumber" THEN
                        RAISE EXCEPTION 'Invoice series organization and initial counter are immutable.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."NextNumber" < OLD."NextNumber"
                       OR NEW."NextNumber"::numeric > OLD."NextNumber"::numeric + 1 THEN
                        RAISE EXCEPTION 'The invoice series counter can only advance by one.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF OLD."NextNumber" <> OLD."InitialNumber"
                       AND NEW."Code" <> OLD."Code" THEN
                        RAISE EXCEPTION 'The series code cannot change after a number has been reserved.'
                            USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $$;

                REVOKE ALL ON FUNCTION public.tfg_guard_billing_rule_version_update() FROM PUBLIC;
                REVOKE ALL ON FUNCTION public.tfg_guard_billing_rule_child() FROM PUBLIC;
                REVOKE ALL ON FUNCTION public.tfg_guard_invoice_series_update() FROM PUBLIC;

                CREATE TRIGGER "TR_BillingRuleVersion_ImmutableWhenUsed"
                BEFORE UPDATE ON public."BillingRuleVersion"
                FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_billing_rule_version_update();

                CREATE TRIGGER "TR_VatRule_ImmutableWhenUsed"
                BEFORE INSERT OR UPDATE OR DELETE ON public."VatRule"
                FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_billing_rule_child();
                CREATE TRIGGER "TR_ExemptionReason_ImmutableWhenUsed"
                BEFORE INSERT OR UPDATE OR DELETE ON public."ExemptionReason"
                FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_billing_rule_child();
                CREATE TRIGGER "TR_WithholdingRule_ImmutableWhenUsed"
                BEFORE INSERT OR UPDATE OR DELETE ON public."WithholdingRule"
                FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_billing_rule_child();

                CREATE TRIGGER "TR_InvoiceSeries_SequentialCounter"
                BEFORE UPDATE ON public."InvoiceSeries"
                FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_invoice_series_update();

                ALTER TABLE public."BillingRuleVersion" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."BillingRuleVersion" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."VatRule" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."VatRule" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."ExemptionReason" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."ExemptionReason" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."WithholdingRule" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."WithholdingRule" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceSeries" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceSeries" FORCE ROW LEVEL SECURITY;

                CREATE POLICY "P_BillingRuleVersion_Owner" ON public."BillingRuleVersion"
                    FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_BillingRuleVersion_Runtime" ON public."BillingRuleVersion"
                    FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);

                CREATE POLICY "P_VatRule_Owner" ON public."VatRule"
                    FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_VatRule_Runtime" ON public."VatRule"
                    FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);

                CREATE POLICY "P_ExemptionReason_Owner" ON public."ExemptionReason"
                    FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_ExemptionReason_Runtime" ON public."ExemptionReason"
                    FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);

                CREATE POLICY "P_WithholdingRule_Owner" ON public."WithholdingRule"
                    FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_WithholdingRule_Runtime" ON public."WithholdingRule"
                    FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);

                CREATE POLICY "P_InvoiceSeries_Owner" ON public."InvoiceSeries"
                    FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_InvoiceSeries_Runtime" ON public."InvoiceSeries"
                    FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TRIGGER "TR_InvoiceSeries_SequentialCounter" ON public."InvoiceSeries";
                DROP TRIGGER "TR_WithholdingRule_ImmutableWhenUsed" ON public."WithholdingRule";
                DROP TRIGGER "TR_ExemptionReason_ImmutableWhenUsed" ON public."ExemptionReason";
                DROP TRIGGER "TR_VatRule_ImmutableWhenUsed" ON public."VatRule";
                DROP TRIGGER "TR_BillingRuleVersion_ImmutableWhenUsed" ON public."BillingRuleVersion";

                DROP POLICY "P_InvoiceSeries_Runtime" ON public."InvoiceSeries";
                DROP POLICY "P_InvoiceSeries_Owner" ON public."InvoiceSeries";
                DROP POLICY "P_WithholdingRule_Runtime" ON public."WithholdingRule";
                DROP POLICY "P_WithholdingRule_Owner" ON public."WithholdingRule";
                DROP POLICY "P_ExemptionReason_Runtime" ON public."ExemptionReason";
                DROP POLICY "P_ExemptionReason_Owner" ON public."ExemptionReason";
                DROP POLICY "P_VatRule_Runtime" ON public."VatRule";
                DROP POLICY "P_VatRule_Owner" ON public."VatRule";
                DROP POLICY "P_BillingRuleVersion_Runtime" ON public."BillingRuleVersion";
                DROP POLICY "P_BillingRuleVersion_Owner" ON public."BillingRuleVersion";

                ALTER TABLE public."InvoiceSeries" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceSeries" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."WithholdingRule" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."WithholdingRule" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."ExemptionReason" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."ExemptionReason" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."VatRule" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."VatRule" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."BillingRuleVersion" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."BillingRuleVersion" DISABLE ROW LEVEL SECURITY;

                DROP FUNCTION public.tfg_guard_invoice_series_update();
                DROP FUNCTION public.tfg_guard_billing_rule_child();
                DROP FUNCTION public.tfg_guard_billing_rule_version_update();
                """);
            migrationBuilder.DropTable(
                name: "ExemptionReason");

            migrationBuilder.DropTable(
                name: "InvoiceSeries");

            migrationBuilder.DropTable(
                name: "VatRule");

            migrationBuilder.DropTable(
                name: "WithholdingRule");

            migrationBuilder.DropTable(
                name: "BillingRuleVersion");
        }
    }
}
