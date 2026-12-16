using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoiceIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IntegrityHash",
                table: "InvoiceRelation",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "IntegrityVersion",
                table: "InvoiceRelation",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IntegrityHash",
                table: "Invoice",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "IntegrityVersion",
                table: "Invoice",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_InvoiceRelation_Integrity",
                table: "InvoiceRelation",
                sql: "(\"IntegrityVersion\" IS NULL AND \"IntegrityHash\" IS NULL) OR (\"IntegrityVersion\" IS NOT NULL AND \"IntegrityVersion\" = 1 AND \"IntegrityHash\" IS NOT NULL AND \"IntegrityHash\" ~ '^[0-9a-f]{64}$')");
            // Los CHECK conservan históricos; los triggers exigen sellos solo en operaciones nuevas.
            migrationBuilder.Sql("""
                CREATE FUNCTION public.tfg_guard_invoice_integrity()
                RETURNS trigger LANGUAGE plpgsql SECURITY INVOKER AS $$
                DECLARE requires_integrity boolean := false;
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        requires_integrity := NEW."Status" = 1;
                    ELSIF OLD."Status" = 0 AND NEW."Status" = 1 THEN
                        requires_integrity := true;
                    END IF;
                    IF requires_integrity AND (
                        NEW."IntegrityVersion" IS DISTINCT FROM 1
                        OR NEW."IntegrityHash" IS NULL
                        OR NEW."IntegrityHash" !~ '^[0-9a-f]{64}$') THEN
                        RAISE EXCEPTION 'La emisión requiere evidencia de integridad.'
                            USING ERRCODE = '23514', CONSTRAINT = 'CK_Invoice_Integrity';
                    END IF;
                    RETURN NEW;
                END; $$;
                REVOKE ALL ON FUNCTION public.tfg_guard_invoice_integrity() FROM PUBLIC;
                CREATE TRIGGER "TR_Invoice_RequireIntegrity"
                    BEFORE INSERT OR UPDATE ON public."Invoice" FOR EACH ROW
                    EXECUTE FUNCTION public.tfg_guard_invoice_integrity();

                CREATE FUNCTION public.tfg_guard_invoice_relation_integrity()
                RETURNS trigger LANGUAGE plpgsql SECURITY INVOKER AS $$
                BEGIN
                    IF NEW."IntegrityVersion" IS DISTINCT FROM 1
                       OR NEW."IntegrityHash" IS NULL
                       OR NEW."IntegrityHash" !~ '^[0-9a-f]{64}$' THEN
                        RAISE EXCEPTION 'La relación requiere evidencia de integridad.'
                            USING ERRCODE = '23514', CONSTRAINT = 'CK_InvoiceRelation_Integrity';
                    END IF;
                    RETURN NEW;
                END; $$;
                REVOKE ALL ON FUNCTION public.tfg_guard_invoice_relation_integrity() FROM PUBLIC;
                CREATE TRIGGER "TR_InvoiceRelation_RequireIntegrity"
                    BEFORE INSERT ON public."InvoiceRelation" FOR EACH ROW
                    EXECUTE FUNCTION public.tfg_guard_invoice_relation_integrity();
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoice_DraftWithoutIntegrity",
                table: "Invoice",
                sql: "\"Status\" <> 0 OR (\"IntegrityVersion\" IS NULL AND \"IntegrityHash\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Invoice_Integrity",
                table: "Invoice",
                sql: "(\"IntegrityVersion\" IS NULL AND \"IntegrityHash\" IS NULL) OR (\"IntegrityVersion\" IS NOT NULL AND \"IntegrityVersion\" = 1 AND \"IntegrityHash\" IS NOT NULL AND \"IntegrityHash\" ~ '^[0-9a-f]{64}$')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "TR_InvoiceRelation_RequireIntegrity" ON public."InvoiceRelation";
                DROP FUNCTION public.tfg_guard_invoice_relation_integrity();
                DROP TRIGGER "TR_Invoice_RequireIntegrity" ON public."Invoice";
                DROP FUNCTION public.tfg_guard_invoice_integrity();
                """);
            migrationBuilder.DropCheckConstraint(
                name: "CK_InvoiceRelation_Integrity",
                table: "InvoiceRelation");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoice_DraftWithoutIntegrity",
                table: "Invoice");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Invoice_Integrity",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "IntegrityHash",
                table: "InvoiceRelation");

            migrationBuilder.DropColumn(
                name: "IntegrityVersion",
                table: "InvoiceRelation");

            migrationBuilder.DropColumn(
                name: "IntegrityHash",
                table: "Invoice");

            migrationBuilder.DropColumn(
                name: "IntegrityVersion",
                table: "Invoice");
        }
    }
}
