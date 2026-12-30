using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Administrative installation only. No account creation or implicit enrolment.
internal static class RuntimeClientAccessSetup
{
    internal const string GrantExecuteSql = "GRANT EXECUTE ON OBJECT::dbo.gmc_s01_ensure_access TO gmc_s01_client;";

    internal static bool Install(SqlConnection connection, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch)
    {
        target.RequireIdentity(connection, tx);
        SqlRuntimeInstaller.RequireIdle(connection, tx);
        SqlWriteScopeLocks.Acquire(connection, tx,
            new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]), 0);
        if (!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(connection, tx, deployment, epoch))
            throw new InvalidOperationException("Exact installed S-01 generation required.");
        using var version = new SqlCommand("SELECT contract_version FROM dbo.gmc_write_runtime WHERE id=1;", connection, tx);
        CreateModule(connection, tx, deployment, epoch, (int)version.ExecuteScalar()!);
        return true;
    }

    internal static void CreateModule(SqlConnection connection, SqlTransaction tx, string deployment, Guid epoch, int version)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) || epoch == Guid.Empty ||
            !SqlRuntimeSecurity.SupportedContractVersion(version) || tx.IsolationLevel != IsolationLevel.ReadCommitted ||
            !ReferenceEquals(tx.Connection, connection))
            throw new InvalidOperationException("Exact deployment and transaction required.");

        // CREATE deliberately fails on a collision. Never adopt an existing
        // role's membership or replace a procedure with unknown EXECUTE grants.
        using var command = new SqlCommand("CREATE ROLE gmc_s01_client AUTHORIZATION dbo;", connection, tx);
        command.ExecuteNonQuery();
        command.CommandText = """
            SELECT CONVERT(varchar(172),sid,1) FROM sys.database_principals
            WHERE name=N'gmc_s01_client' AND type='R';
            """;
        var roleSid = (string)command.ExecuteScalar()!;
        command.CommandText = ModuleSql(deployment,epoch,version,roleSid);
        command.ExecuteNonQuery();
        command.CommandText = GrantExecuteSql;
        command.ExecuteNonQuery();
    }

    internal static string ModuleSql(string deployment,Guid epoch,int version,string roleSid) => $"""
            CREATE PROCEDURE dbo.gmc_s01_ensure_access
                @nonce nvarchar(32), @epoch uniqueidentifier, @version int
            WITH EXECUTE AS OWNER
            AS
            BEGIN
                SET NOCOUNT ON;
                SET XACT_ABORT ON;
                IF @@TRANCOUNT=0 THROW 51006,'Access transaction required',1;
                DECLARE @lock int;
                EXEC @lock=sys.sp_getapplock @Resource=N'{SqlWriteScopeKey.ForProtocol().Resource}',@LockMode=N'Shared',
                    @LockOwner=N'Transaction',@LockTimeout=5000;
                IF @lock<0 THROW 51006,'Protocol maintenance in progress',1;
                EXEC @lock=sys.sp_getapplock @Resource=N'GMC.S01.ClientAccess',@LockMode=N'Exclusive',
                    @LockOwner=N'Transaction',@LockTimeout=5000;
                IF @lock<0 THROW 51006,'Access setup busy',1;
                DECLARE @role int=(SELECT principal_id FROM sys.database_principals
                    WHERE name=N'gmc_s01_client' AND type='R' AND sid={roleSid});
                IF CASE WHEN @role IS NOT NULL AND @version={version} AND @epoch='{epoch:D}'
                    AND CONVERT(varbinary(64),@nonce)=CONVERT(varbinary(64),N'{deployment}')
                    AND ({SqlRuntimeAdmission.IdentityPredicateFor(version)})
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND epoch=@epoch)
                    AND ({SqlWriteProtocolSchema.ActiveTrackingPredicate})
                    AND ({SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate})
                    THEN 1 ELSE 0 END<>1 THROW 51006,'Access target mismatch',1;

                -- GRANT on a denied permission would replace that DENY.
                IF EXISTS(SELECT 1 FROM sys.database_permissions WHERE grantee_principal_id=@role AND state='D')
                    THROW 51006,'Explicit role denial',1;
                IF NOT EXISTS(SELECT 1 FROM sys.database_permissions WHERE grantee_principal_id=@role
                    AND class=0 AND permission_name=N'VIEW DEFINITION' AND state IN ('G','W'))
                    GRANT VIEW DEFINITION TO gmc_s01_client;

                -- No caller-supplied SQL, recipient, object or permission. Identifiers
                -- come from QUOTENAME on the guarded catalog or from fixed literals.
                DECLARE @sql nvarchar(max);
                DECLARE pending CURSOR LOCAL FAST_FORWARD FOR
                    SELECT N'GRANT '+r.permission_name+N' ON OBJECT::'+r.object_name+N' TO gmc_s01_client;'
                    FROM ({SqlRuntimeClientAccess.RequiredObjects}) r
                    WHERE NOT EXISTS(SELECT 1 FROM sys.database_permissions p
                        WHERE p.grantee_principal_id=@role AND p.class=1 AND p.minor_id=0
                        AND p.major_id=OBJECT_ID(r.object_name,N'U') AND p.permission_name=r.permission_name
                        AND p.state IN ('G','W'));
                OPEN pending;
                FETCH NEXT FROM pending INTO @sql;
                WHILE @@FETCH_STATUS=0
                BEGIN
                    EXEC sys.sp_executesql @sql;
                    FETCH NEXT FROM pending INTO @sql;
                END;
                CLOSE pending;
                DEALLOCATE pending;
            END;
            """;
}
