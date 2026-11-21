namespace TFG.Migrator.Preflight;

public sealed record ServerIdentity(
    string Database,
    string ServerAddress,
    int ServerPort,
    int ServerVersionNumber,
    string SessionUser,
    string CurrentUser,
    int BackendProcessId,
    string DatabaseOwner,
    string PublicSchemaOwner,
    string? ClusterName = null);

public sealed record RoleFacts(
    string Name,
    bool CanLogin,
    bool IsSuperuser,
    bool CanCreateDatabase,
    bool CanCreateRoles,
    bool CanReplicate,
    bool CanBypassRls,
    bool HasUnexpectedRoleMembership);

public sealed record DatabaseObject(string Schema, string Name, string Kind);

public sealed record PreflightSnapshot(
    ServerIdentity Identity,
    IReadOnlyDictionary<string, RoleFacts> Roles,
    bool MigratorCanAssumeOwner,
    bool RuntimeIsMemberOfOwner,
    bool RuntimeCanConnect,
    bool RuntimeCanCreateDatabaseObjects,
    bool RuntimeCanCreateTemporaryObjects,
    bool RuntimeCanUsePublicSchema,
    bool RuntimeCanCreateInPublicSchema,
    IReadOnlyList<string> UserSchemas,
    IReadOnlyList<string> Extensions,
    bool MigrationHistoryExists,
    IReadOnlyList<string> MigrationIds,
    IReadOnlyList<DatabaseObject> UserObjects);

public sealed record PreflightResult(IReadOnlyList<string> Errors)
{
    public bool IsApproved => Errors.Count == 0;
}
