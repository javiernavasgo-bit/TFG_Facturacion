namespace TFG.Application.Authorization;

/// <summary>
/// Permisos operativos aprobados para los usuarios de una organización.
/// </summary>
public enum OrganizationPermission
{
    ViewInvoices,
    CreateInvoices,
    IssueInvoices,
    RectifyInvoices,
    CancelInvoices,
    ViewImportHistory,
    ManageClients,
    ManageProducts,
    ImportInvoices,
    ManageUsers,
    ManagePermissions,
    ManageFiscalSettings,
    ManageSubscription
}

/// <summary>
/// Roles ordinarios de una membresía empresarial. El administrador global
/// no es un rol de organización y no obtiene permisos mediante esta política.
/// </summary>
public enum OrganizationRole
{
    Standard,
    Admin
}
