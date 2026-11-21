namespace TFG.Application.Authorization;

/// <summary>
/// Evalúa la matriz aprobada del Anexo B y el cierre C.2 de la especificación
/// v2.6. La política no autentica al usuario ni determina cómo se persisten
/// los permisos; esas responsabilidades corresponden a capas externas.
/// </summary>
public static class OrganizationPermissionPolicy
{
    public static bool Allows(
        OrganizationRole role,
        bool membershipIsActive,
        OrganizationPermission permission,
        IReadOnlySet<OrganizationPermission>? individuallyGrantedPermissions = null)
    {
        if (!membershipIsActive || !Enum.IsDefined(role) || !Enum.IsDefined(permission))
        {
            return false;
        }

        if (role == OrganizationRole.Admin)
        {
            return true;
        }

        return permission switch
        {
            OrganizationPermission.ViewInvoices
                or OrganizationPermission.CreateInvoices
                or OrganizationPermission.IssueInvoices
                or OrganizationPermission.RectifyInvoices
                or OrganizationPermission.CancelInvoices
                or OrganizationPermission.ViewImportHistory => true,

            OrganizationPermission.ManageClients
                or OrganizationPermission.ManageProducts
                or OrganizationPermission.ImportInvoices =>
                    individuallyGrantedPermissions?.Contains(permission) == true,

            OrganizationPermission.ManageUsers
                or OrganizationPermission.ManagePermissions
                or OrganizationPermission.ManageFiscalSettings
                or OrganizationPermission.ManageSubscription => false,

            _ => false
        };
    }
}
