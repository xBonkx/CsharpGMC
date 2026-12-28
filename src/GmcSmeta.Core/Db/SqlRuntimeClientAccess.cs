using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static class SqlRuntimeClientAccess
{
    // One inventory for About, startup and the administrative provisioning module.
    // Service tables are read-only, except for appending new journal entries.
    internal const string RequiredObjects = $"""
        SELECT N'dbo.'+QUOTENAME(t.name) AS object_name, p.permission_name
        FROM sys.tables t CROSS JOIN (VALUES(N'SELECT'),(N'INSERT'),(N'UPDATE'),(N'DELETE')) p(permission_name)
        WHERE {SqlWriteProtocolSchema.BusinessTablePredicate}
        UNION ALL
        SELECT N'dbo.gmc_write_operations',p.permission_name
        FROM (VALUES(N'SELECT'),(N'INSERT'),(N'VIEW CHANGE TRACKING')) p(permission_name)
        UNION ALL
        SELECT m.object_name,N'SELECT' FROM (VALUES(N'dbo.gmc_write_protocol'),(N'dbo.gmc_write_guard_manifest'),
            (N'dbo.gmc_write_adapters'),(N'dbo.gmc_write_runtime')) m(object_name)
        """;

    internal sealed class AccessException(Exception? cause = null)
        : InvalidOperationException("S-01 client permissions could not be confirmed.", cause);

    // Run once on the selected runtime transport, before the navigation Snapshot.
    // Existing fully provisioned users do not need a role or an installed procedure.
    internal static void Ensure(SqlConnection connection, string deployment, Guid epoch, int version, CancellationToken token)
    {
        if (SqlRuntimeHealthCheck.MissingPermissions(connection, token).Count == 0) return;

        using var tx = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            using var command = new SqlCommand("""
                IF ISNULL(IS_ROLEMEMBER(N'gmc_s01_client'),0)<>1 OR
                   ISNULL(HAS_PERMS_BY_NAME(N'dbo.gmc_s01_ensure_access',N'OBJECT',N'EXECUTE'),0)<>1
                    THROW 51006,'S-01 client access is not configured',1;
                EXEC dbo.gmc_s01_ensure_access @deployment,@epoch,@version;
                """, connection, tx) { CommandTimeout = 10 };
            command.Parameters.Add("@deployment", SqlDbType.NVarChar, 32).Value = deployment;
            command.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
            command.Parameters.Add("@version", SqlDbType.Int).Value = version;
            command.ExecuteNonQueryAsync(token).GetAwaiter().GetResult();

            // Back in the caller's context. Any unresolved DENY or incompatible
            // manifest rolls back the entire repair, including the role grants.
            if (SqlRuntimeHealthCheck.MissingPermissions(connection, token, tx).Count != 0 ||
                !SqlRuntimeObjectCreateUpgrade.HasExactInstallation(connection, tx, deployment, epoch, version))
                throw new AccessException();
            token.ThrowIfCancellationRequested();
            tx.Commit();
        }
        catch (SqlException ex)
        {
            token.ThrowIfCancellationRequested();
            throw new AccessException(ex);
        }
    }
}
