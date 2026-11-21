using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations;

public partial class RestrictOrganizationMembershipRead : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP POLICY "P_OrganizationMembership_Select"
                ON public."OrganizationMembership";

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

                (
                    NULLIF(
                        current_setting('app.user_id', true),
                        ''
                    ) IS NOT NULL
                    AND
                    current_setting(
                        'app.organization_membership_management',
                        true
                    ) = 'true'
                    AND "OrganizationId" = NULLIF(
                        current_setting('app.organization_id', true),
                        ''
                    )::uuid
                )
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP POLICY "P_OrganizationMembership_Select"
                ON public."OrganizationMembership";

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
            """);
    }
}
