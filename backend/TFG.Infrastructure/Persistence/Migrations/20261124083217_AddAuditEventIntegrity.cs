using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditEventIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IntegrityHash",
                table: "AuditEvent",
                type: "varchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "IntegrityVersion",
                table: "AuditEvent",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AuditEvent_Integrity",
                table: "AuditEvent",
                sql: "(\"IntegrityVersion\" IS NULL AND \"IntegrityHash\" IS NULL)\nOR (\"IntegrityVersion\" IS NOT NULL AND \"IntegrityVersion\" = 1\n    AND \"IntegrityHash\" IS NOT NULL AND \"IntegrityHash\" ~ '^[0-9a-f]{64}$')");

            migrationBuilder.Sql("""
                CREATE FUNCTION public.tfg_guard_audit_event_integrity()
                RETURNS trigger LANGUAGE plpgsql SECURITY INVOKER AS $$
                BEGIN
                    IF NEW."IntegrityVersion" IS DISTINCT FROM 1
                       OR NEW."IntegrityHash" IS NULL
                       OR NEW."IntegrityHash" !~ '^[0-9a-f]{64}$' THEN
                        RAISE EXCEPTION 'New audit events require integrity evidence.'
                            USING ERRCODE = '23514', CONSTRAINT = 'CK_AuditEvent_Integrity';
                    END IF;
                    RETURN NEW;
                END; $$;
                REVOKE ALL ON FUNCTION public.tfg_guard_audit_event_integrity() FROM PUBLIC;
                CREATE TRIGGER "TR_AuditEvent_RequireIntegrity"
                    BEFORE INSERT ON public."AuditEvent" FOR EACH ROW
                    EXECUTE FUNCTION public.tfg_guard_audit_event_integrity();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER "TR_AuditEvent_RequireIntegrity" ON public."AuditEvent";
                DROP FUNCTION public.tfg_guard_audit_event_integrity();
                """);
            // Esta reversión elimina las huellas almacenadas, no solo su validación.
            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditEvent_Integrity",
                table: "AuditEvent");

            migrationBuilder.DropColumn(
                name: "IntegrityHash",
                table: "AuditEvent");

            migrationBuilder.DropColumn(
                name: "IntegrityVersion",
                table: "AuditEvent");
        }
    }
}
