using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One opt-in manifest extension for an already installed local test runtime.</summary>
internal static class SqlRuntimeObjectCreateUpgrade
{
    internal static bool Enable(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.ReadCommitted ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) || epoch == Guid.Empty)
            throw new InvalidOperationException("Explicit transaction, deployment and epoch required.");
        target.RequireIdentity(conn, tx);
        SqlRuntimeInstaller.RequireIdle(conn, tx);
        SqlWriteScopeLocks.Acquire(conn, tx, new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]), 0);
        RequireExactInstallation(conn, tx, deployment, epoch);
        using var cmd = new SqlCommand("""
            SELECT protocol_version,enabled FROM dbo.gmc_write_adapters WITH(UPDLOCK,HOLDLOCK)
            WHERE DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind);
            """, conn, tx);
        cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind;
        using (var reader = cmd.ExecuteReader())
        {
            if (reader.Read())
            {
                if (reader.GetInt32(0) != 2 || !reader.GetBoolean(1) || reader.Read())
                    throw new InvalidOperationException("Adapter was disabled or has unexpected metadata; no implicit enable or repair.");
                return false; // An already enabled exact kind is an inspection, not another write.
            }
        }
        cmd.CommandText = "INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,1);";
        if (SqlDmlCount.Execute(cmd) != 1)
            throw new InvalidOperationException("Expected one new adapter row.");
        RequireExactInstallation(conn, tx, deployment, epoch);
        return true;
    }

    private static void RequireExactInstallation(SqlConnection conn, SqlTransaction tx, string deployment, Guid epoch)
    {
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        var registry = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(cmd);
        cmd.CommandText = """
            SELECT CASE WHEN EXISTS(
                SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id
                WHERE r.id=1 AND r.contract_version=1 AND p.protocol_version=2 AND p.epoch=@epoch AND r.epoch=p.epoch
                  AND DATALENGTH(r.deployment_id)=DATALENGTH(@deployment)
                  AND CONVERT(varbinary(64),r.deployment_id)=CONVERT(varbinary(64),@deployment)
                  AND CONVERT(varbinary(256),r.database_name)=CONVERT(varbinary(256),DB_NAME())
                  AND CONVERT(varbinary(512),r.server_name)=CONVERT(varbinary(512),@@SERVERNAME))
            """ + " AND (" + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ") AND (" +
            SqlWriteProtocolSchema.ActiveTrackingPredicate + ") AND (" +
            SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate + ") AND (" + registry +
            ") THEN 1 ELSE 0 END;";
        cmd.Parameters.Add("@deployment", SqlDbType.NVarChar, 32).Value = deployment;
        cmd.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
        if (!Equals(cmd.ExecuteScalar(), 1) || !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default))
            throw new InvalidOperationException("Installed S-01 deployment, exact manifest, guards or journal did not match.");
    }
}
