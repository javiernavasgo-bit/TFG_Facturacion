using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TFG.Migrator.Execution;

// EF recibe una conexión ya abierta. Si se pierde, no puede sustituir la sesión validada.
public sealed class VerifiedSessionInterceptor : DbConnectionInterceptor
{
    private const string ReopenError = "No se permite abrir otra conexión después de verificar la sesión de instalación.";

    public override InterceptionResult ConnectionOpening(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        => throw new InvalidOperationException(ReopenError);

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
        CancellationToken cancellationToken = default)
        => throw new InvalidOperationException(ReopenError);
}
