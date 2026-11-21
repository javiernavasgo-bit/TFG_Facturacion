using TFG.Application.Authorization;

namespace TFG.Tests;

public class OrganizationPermissionPolicyTests
{
    [Theory]
    [InlineData(OrganizationPermission.ViewInvoices)]
    [InlineData(OrganizationPermission.CreateInvoices)]
    [InlineData(OrganizationPermission.IssueInvoices)]
    [InlineData(OrganizationPermission.RectifyInvoices)]
    [InlineData(OrganizationPermission.CancelInvoices)]
    [InlineData(OrganizationPermission.ViewImportHistory)]
    public void StandardMemberAlwaysHasBasicInvoiceAndHistoryPermissions(
        OrganizationPermission permission)
    {
        var allowed = OrganizationPermissionPolicy.Allows(
            OrganizationRole.Standard,
            membershipIsActive: true,
            permission);

        Assert.True(allowed);
    }

    [Theory]
    [InlineData(OrganizationPermission.ManageClients)]
    [InlineData(OrganizationPermission.ManageProducts)]
    [InlineData(OrganizationPermission.ImportInvoices)]
    public void StandardMemberNeedsIndividualGrantForOperationalManagement(
        OrganizationPermission permission)
    {
        var denied = OrganizationPermissionPolicy.Allows(
            OrganizationRole.Standard,
            membershipIsActive: true,
            permission);
        var allowed = OrganizationPermissionPolicy.Allows(
            OrganizationRole.Standard,
            membershipIsActive: true,
            permission,
            new HashSet<OrganizationPermission> { permission });

        Assert.False(denied);
        Assert.True(allowed);
    }

    [Theory]
    [InlineData(OrganizationPermission.ManageUsers)]
    [InlineData(OrganizationPermission.ManagePermissions)]
    [InlineData(OrganizationPermission.ManageFiscalSettings)]
    [InlineData(OrganizationPermission.ManageSubscription)]
    public void StandardMemberCannotManageAdministratorResponsibilities(
        OrganizationPermission permission)
    {
        var allowed = OrganizationPermissionPolicy.Allows(
            OrganizationRole.Standard,
            membershipIsActive: true,
            permission,
            Enum.GetValues<OrganizationPermission>().ToHashSet());

        Assert.False(allowed);
    }

    [Theory]
    [MemberData(nameof(AllPermissions))]
    public void ActiveOrganizationAdministratorHasAllOrganizationPermissions(
        OrganizationPermission permission)
    {
        var allowed = OrganizationPermissionPolicy.Allows(
            OrganizationRole.Admin,
            membershipIsActive: true,
            permission);

        Assert.True(allowed);
    }

    [Theory]
    [InlineData(OrganizationRole.Standard, OrganizationPermission.ViewInvoices)]
    [InlineData(OrganizationRole.Admin, OrganizationPermission.ManageUsers)]
    public void InactiveMembershipHasNoPermissions(
        OrganizationRole role,
        OrganizationPermission permission)
    {
        var allowed = OrganizationPermissionPolicy.Allows(
            role,
            membershipIsActive: false,
            permission,
            Enum.GetValues<OrganizationPermission>().ToHashSet());

        Assert.False(allowed);
    }

    [Fact]
    public void UndefinedRoleAndPermissionAreDenied()
    {
        Assert.False(OrganizationPermissionPolicy.Allows(
            (OrganizationRole)999,
            membershipIsActive: true,
            OrganizationPermission.ViewInvoices));

        Assert.False(OrganizationPermissionPolicy.Allows(
            OrganizationRole.Standard,
            membershipIsActive: true,
            (OrganizationPermission)999));
    }

    public static IEnumerable<object[]> AllPermissions()
        => Enum.GetValues<OrganizationPermission>()
            .Select(permission => new object[] { permission });
}
