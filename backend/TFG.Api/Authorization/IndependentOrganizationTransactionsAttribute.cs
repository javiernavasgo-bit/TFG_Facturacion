namespace TFG.Api.Authorization;

/// <summary>
/// Identifica los endpoints autenticados cuyas operaciones de escritura se ejecutan
/// mediante IOrganizationUnitOfWorkRunner, en lugar de utilizar una única transacción
/// para toda la petición. OrganizationRequestContextMiddleware sigue encargándose
/// de la autenticación y autorización.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IndependentOrganizationTransactionsAttribute : Attribute
{
}
