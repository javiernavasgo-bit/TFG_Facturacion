
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    public partial class EnableOrganizationRls : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                -- =====================================================
                -- 1. ORGANIZATION
                -- =====================================================

                ALTER TABLE public."Organization"
                    ENABLE ROW LEVEL SECURITY;

                -- Política de mantenimiento para tfg_owner.
                CREATE POLICY "P_Organization_Owner"
                ON public."Organization"
                FOR ALL
                TO tfg_owner
                USING (true)
                WITH CHECK (true);

                -- Lectura: únicamente la organización actual.
                CREATE POLICY "P_Organization_Select"
                ON public."Organization"
                FOR SELECT
                TO tfg_runtime
                USING (
                    "Id" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                -- Alta: el identificador debe coincidir
                -- con el contexto de organización.
                CREATE POLICY "P_Organization_Insert"
                ON public."Organization"
                FOR INSERT
                TO tfg_runtime
                WITH CHECK (
                    "Id" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                -- Modificación: únicamente la organización actual.
                CREATE POLICY "P_Organization_Update"
                ON public."Organization"
                FOR UPDATE
                TO tfg_runtime
                USING (
                    "Id" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                )
                WITH CHECK (
                    "Id" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                ALTER TABLE public."Organization"
                    FORCE ROW LEVEL SECURITY;


                -- =====================================================
                -- 2. ORGANIZATION MEMBERSHIP
                -- =====================================================

                ALTER TABLE public."OrganizationMembership"
                    ENABLE ROW LEVEL SECURITY;

                -- Política de mantenimiento para tfg_owner.
                CREATE POLICY "P_OrganizationMembership_Owner"
                ON public."OrganizationMembership"
                FOR ALL
                TO tfg_owner
                USING (true)
                WITH CHECK (true);

                -- Lectura:
                -- a) Membresía propia durante el bootstrap.
                -- b) Membresías de la organización actual.
                CREATE POLICY "P_OrganizationMembership_Select"
                ON public."OrganizationMembership"
                FOR SELECT
                TO tfg_runtime
                USING (
                    "UserId" = NULLIF(
                        current_setting('app.user_id', true),
                        ''
                    )::uuid

                    OR

                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                -- Alta de membresías dentro de la organización actual.
                CREATE POLICY "P_OrganizationMembership_Insert"
                ON public."OrganizationMembership"
                FOR INSERT
                TO tfg_runtime
                WITH CHECK (
                    "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                );

                -- Modificación limitada a la organización actual.
                CREATE POLICY "P_OrganizationMembership_Update"
                ON public."OrganizationMembership"
                FOR UPDATE
                TO tfg_runtime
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

                ALTER TABLE public."OrganizationMembership"
                    FORCE ROW LEVEL SECURITY;
                """
            );
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                -- Eliminar políticas de OrganizationMembership.
                DROP POLICY IF EXISTS
                    "P_OrganizationMembership_Update"
                    ON public."OrganizationMembership";

                DROP POLICY IF EXISTS
                    "P_OrganizationMembership_Insert"
                    ON public."OrganizationMembership";

                DROP POLICY IF EXISTS
                    "P_OrganizationMembership_Select"
                    ON public."OrganizationMembership";

                DROP POLICY IF EXISTS
                    "P_OrganizationMembership_Owner"
                    ON public."OrganizationMembership";

                -- Eliminar políticas de Organization.
                DROP POLICY IF EXISTS
                    "P_Organization_Update"
                    ON public."Organization";

                DROP POLICY IF EXISTS
                    "P_Organization_Insert"
                    ON public."Organization";

                DROP POLICY IF EXISTS
                    "P_Organization_Select"
                    ON public."Organization";

                DROP POLICY IF EXISTS
                    "P_Organization_Owner"
                    ON public."Organization";

                -- Restaurar el estado anterior.
                ALTER TABLE public."OrganizationMembership"
                    NO FORCE ROW LEVEL SECURITY;

                ALTER TABLE public."OrganizationMembership"
                    DISABLE ROW LEVEL SECURITY;

                ALTER TABLE public."Organization"
                    NO FORCE ROW LEVEL SECURITY;

                ALTER TABLE public."Organization"
                    DISABLE ROW LEVEL SECURITY;
                """
            );
        }
    }
}
