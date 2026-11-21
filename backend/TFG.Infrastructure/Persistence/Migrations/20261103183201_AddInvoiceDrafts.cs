using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoiceDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_Product_Id_OrganizationId",
                table: "Product",
                columns: new[] { "Id", "OrganizationId" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Customer_Id_OrganizationId",
                table: "Customer",
                columns: new[] { "Id", "OrganizationId" });

            migrationBuilder.CreateTable(
                name: "Invoice",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    BillingRuleVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    IssuerBusinessName = table.Column<string>(type: "text", nullable: false),
                    IssuerTaxId = table.Column<string>(type: "text", nullable: false),
                    IssuerFiscalAddress = table.Column<string>(type: "text", nullable: false),
                    IssuerPostalCode = table.Column<string>(type: "text", nullable: false),
                    IssuerCity = table.Column<string>(type: "text", nullable: false),
                    IssuerProvince = table.Column<string>(type: "text", nullable: true),
                    IssuerCountryCode = table.Column<string>(type: "text", nullable: false),
                    IssuerEmail = table.Column<string>(type: "text", nullable: true),
                    IssuerPhone = table.Column<string>(type: "text", nullable: true),
                    CustomerCodeSnapshot = table.Column<string>(type: "text", nullable: false),
                    CustomerNameSnapshot = table.Column<string>(type: "text", nullable: false),
                    CustomerTaxIdSnapshot = table.Column<string>(type: "text", nullable: false),
                    CustomerFiscalAddressSnapshot = table.Column<string>(type: "text", nullable: true),
                    CustomerPostalCodeSnapshot = table.Column<string>(type: "text", nullable: true),
                    CustomerCitySnapshot = table.Column<string>(type: "text", nullable: true),
                    CustomerProvinceSnapshot = table.Column<string>(type: "text", nullable: true),
                    CustomerCountryCodeSnapshot = table.Column<string>(type: "text", nullable: true),
                    CustomerEmailSnapshot = table.Column<string>(type: "text", nullable: true),
                    CustomerPhoneSnapshot = table.Column<string>(type: "text", nullable: true),
                    RequestedGlobalDiscountAmount = table.Column<decimal>(type: "numeric", nullable: true),
                    GrossAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    LineDiscountAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    NetBeforeGlobalDiscount = table.Column<decimal>(type: "numeric", nullable: false),
                    GlobalDiscountAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    TaxableBase = table.Column<decimal>(type: "numeric", nullable: false),
                    VatAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    TotalAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Invoice", x => x.Id);
                    table.UniqueConstraint("AK_Invoice_Id_OrganizationId", x => new { x.Id, x.OrganizationId });
                    table.ForeignKey(
                        name: "FK_Invoice_BillingRuleVersion_BillingRuleVersionId_Organizatio~",
                        columns: x => new { x.BillingRuleVersionId, x.OrganizationId },
                        principalTable: "BillingRuleVersion",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Invoice_Customer_CustomerId_OrganizationId",
                        columns: x => new { x.CustomerId, x.OrganizationId },
                        principalTable: "Customer",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Invoice_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceLine",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: true),
                    LineOrder = table.Column<int>(type: "integer", nullable: false),
                    DescriptionSnapshot = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "numeric", nullable: false),
                    DiscountType = table.Column<int>(type: "integer", nullable: true),
                    DiscountValue = table.Column<decimal>(type: "numeric", nullable: true),
                    GrossAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    LineDiscountAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    NetAmount = table.Column<decimal>(type: "numeric", nullable: false),
                    VatRuleCodeSnapshot = table.Column<string>(type: "text", nullable: false),
                    VatRuleDescriptionSnapshot = table.Column<string>(type: "text", nullable: false),
                    VatRatePercentSnapshot = table.Column<decimal>(type: "numeric", nullable: false),
                    IsExempt = table.Column<bool>(type: "boolean", nullable: false),
                    ExemptionReasonCodeSnapshot = table.Column<string>(type: "text", nullable: true),
                    ExemptionReasonDescriptionSnapshot = table.Column<string>(type: "text", nullable: true),
                    BillingRuleVersionNumberSnapshot = table.Column<int>(type: "integer", nullable: false),
                    WithholdingRuleCodeSnapshot = table.Column<string>(type: "text", nullable: true),
                    WithholdingRuleDescriptionSnapshot = table.Column<string>(type: "text", nullable: true),
                    WithholdingRatePercentSnapshot = table.Column<decimal>(type: "numeric", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceLine", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceLine_Invoice_InvoiceId_OrganizationId",
                        columns: x => new { x.InvoiceId, x.OrganizationId },
                        principalTable: "Invoice",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InvoiceLine_Product_ProductId_OrganizationId",
                        columns: x => new { x.ProductId, x.OrganizationId },
                        principalTable: "Product",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceTaxBreakdown",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    VatRuleCodeSnapshot = table.Column<string>(type: "text", nullable: false),
                    VatRuleDescriptionSnapshot = table.Column<string>(type: "text", nullable: false),
                    VatRatePercentSnapshot = table.Column<decimal>(type: "numeric", nullable: false),
                    IsExempt = table.Column<bool>(type: "boolean", nullable: false),
                    ExemptionReasonCodeSnapshot = table.Column<string>(type: "text", nullable: true),
                    ExemptionReasonDescriptionSnapshot = table.Column<string>(type: "text", nullable: true),
                    BillingRuleVersionNumberSnapshot = table.Column<int>(type: "integer", nullable: false),
                    BaseBeforeGlobalDiscount = table.Column<decimal>(type: "numeric", nullable: false),
                    GlobalDiscountAllocated = table.Column<decimal>(type: "numeric", nullable: false),
                    TaxableBase = table.Column<decimal>(type: "numeric", nullable: false),
                    VatAmount = table.Column<decimal>(type: "numeric", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceTaxBreakdown", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceTaxBreakdown_Invoice_InvoiceId_OrganizationId",
                        columns: x => new { x.InvoiceId, x.OrganizationId },
                        principalTable: "Invoice",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Invoice_BillingRuleVersionId_OrganizationId",
                table: "Invoice",
                columns: new[] { "BillingRuleVersionId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_Invoice_CustomerId_OrganizationId",
                table: "Invoice",
                columns: new[] { "CustomerId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_Invoice_OrganizationId",
                table: "Invoice",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceLine_InvoiceId_OrganizationId",
                table: "InvoiceLine",
                columns: new[] { "InvoiceId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceLine_ProductId_OrganizationId",
                table: "InvoiceLine",
                columns: new[] { "ProductId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceTaxBreakdown_InvoiceId_OrganizationId",
                table: "InvoiceTaxBreakdown",
                columns: new[] { "InvoiceId", "OrganizationId" });

            migrationBuilder.Sql(
                """
                ALTER TABLE public."Invoice" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."Invoice" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceLine" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceLine" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceTaxBreakdown" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceTaxBreakdown" FORCE ROW LEVEL SECURITY;
                CREATE POLICY "P_Invoice_Owner" ON public."Invoice" FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_Invoice_Runtime" ON public."Invoice" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);
                CREATE POLICY "P_InvoiceLine_Owner" ON public."InvoiceLine" FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_InvoiceLine_Runtime" ON public."InvoiceLine" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);
                CREATE POLICY "P_InvoiceTaxBreakdown_Owner" ON public."InvoiceTaxBreakdown" FOR ALL TO tfg_owner USING (true) WITH CHECK (true);
                CREATE POLICY "P_InvoiceTaxBreakdown_Runtime" ON public."InvoiceTaxBreakdown" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);

                CREATE FUNCTION public.tfg_guard_invoice_draft_update() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."Status" <> 0 THEN RAISE EXCEPTION 'Only draft invoices can be changed.' USING ERRCODE = '23514'; END IF;
                    IF NEW."Status" <> 0 OR NEW."OrganizationId" <> OLD."OrganizationId" THEN
                        RAISE EXCEPTION 'Draft invoices cannot be issued or moved between organizations.' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END; $$;
                CREATE FUNCTION public.tfg_guard_invoice_child_draft() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE parent_status integer; parent_id uuid; tenant_id uuid;
                BEGIN
                    IF TG_OP = 'DELETE' THEN parent_id := OLD."InvoiceId"; tenant_id := OLD."OrganizationId";
                    ELSE parent_id := NEW."InvoiceId"; tenant_id := NEW."OrganizationId"; END IF;
                    SELECT "Status" INTO parent_status FROM public."Invoice" WHERE "Id" = parent_id AND "OrganizationId" = tenant_id FOR UPDATE;
                    IF parent_status IS DISTINCT FROM 0 THEN RAISE EXCEPTION 'Only draft invoice details can be changed.' USING ERRCODE = '23514'; END IF;
                    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                    RETURN NEW;
                END; $$;
                REVOKE ALL ON FUNCTION public.tfg_guard_invoice_draft_update() FROM PUBLIC;
                REVOKE ALL ON FUNCTION public.tfg_guard_invoice_child_draft() FROM PUBLIC;
                CREATE TRIGGER "TR_Invoice_DraftOnly" BEFORE UPDATE ON public."Invoice" FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_invoice_draft_update();
                CREATE TRIGGER "TR_InvoiceLine_DraftOnly" BEFORE INSERT OR UPDATE OR DELETE ON public."InvoiceLine" FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_invoice_child_draft();
                CREATE TRIGGER "TR_InvoiceTaxBreakdown_DraftOnly" BEFORE INSERT OR UPDATE OR DELETE ON public."InvoiceTaxBreakdown" FOR EACH ROW EXECUTE FUNCTION public.tfg_guard_invoice_child_draft();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "TR_InvoiceTaxBreakdown_DraftOnly" ON public."InvoiceTaxBreakdown";
                DROP TRIGGER "TR_InvoiceLine_DraftOnly" ON public."InvoiceLine";
                DROP TRIGGER "TR_Invoice_DraftOnly" ON public."Invoice";
                DROP FUNCTION public.tfg_guard_invoice_child_draft();
                DROP FUNCTION public.tfg_guard_invoice_draft_update();
                DROP POLICY "P_InvoiceTaxBreakdown_Runtime" ON public."InvoiceTaxBreakdown";
                DROP POLICY "P_InvoiceTaxBreakdown_Owner" ON public."InvoiceTaxBreakdown";
                DROP POLICY "P_InvoiceLine_Runtime" ON public."InvoiceLine";
                DROP POLICY "P_InvoiceLine_Owner" ON public."InvoiceLine";
                DROP POLICY "P_Invoice_Runtime" ON public."Invoice";
                DROP POLICY "P_Invoice_Owner" ON public."Invoice";
                ALTER TABLE public."InvoiceTaxBreakdown" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceTaxBreakdown" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceLine" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."InvoiceLine" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."Invoice" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."Invoice" DISABLE ROW LEVEL SECURITY;
                """);
            migrationBuilder.DropTable(
                name: "InvoiceLine");

            migrationBuilder.DropTable(
                name: "InvoiceTaxBreakdown");

            migrationBuilder.DropTable(
                name: "Invoice");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Product_Id_OrganizationId",
                table: "Product");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Customer_Id_OrganizationId",
                table: "Customer");
        }
    }
}
