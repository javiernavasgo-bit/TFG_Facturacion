namespace TFG.Api.Authorization;

/// <summary>
/// Marks an authenticated endpoint whose writes are performed through
/// IOrganizationUnitOfWorkRunner, rather than one request-wide transaction.
/// OrganizationRequestContextMiddleware still authenticates and authorizes it.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IndependentOrganizationTransactionsAttribute : Attribute
{
}
