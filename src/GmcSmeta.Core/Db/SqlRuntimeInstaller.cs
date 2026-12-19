using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Separately authorized installation in an existing schema32 database.
/// No fixture provenance, schema-version migration, business DML, retry or implicit repair.</summary>
internal static class SqlRuntimeInstaller
{
    // SUSER_SID resolves an existing Windows account even before CREATE LOGIN.
    // Absence must be proved from the server catalog, including SID aliases.
    internal const string UnmappedPrincipalSql = "SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM sys.server_principals " +
        "WHERE name=@login OR sid=SUSER_SID(@login)) AND DATABASE_PRINCIPAL_ID(@user) IS NULL THEN 1 ELSE 0 END;";
    internal sealed record Result(string Deployment, Guid Epoch, int Guards, int Adapters);
    internal static readonly string[] AddedTables = ["gmc_write_protocol", "gmc_write_guard_manifest",
        "gmc_write_adapters", "gmc_write_operations", "gmc_write_runtime", "gmc_write_runtime_principals"];

    internal static void RequirePristine(SqlConnection conn, SqlTransaction? tx = null)
    {
        using var command = new SqlCommand("""
            SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID(N'dbo')
                AND (name LIKE N'gmc[_]write[_]%' OR name LIKE N'gmc[_]v2[_]guard[_]%'))
              AND NOT EXISTS(SELECT 1 FROM sys.change_tracking_tables)
              AND NOT EXISTS(SELECT 1 FROM sys.tables WHERE is_ms_shipped=0 AND schema_id<>SCHEMA_ID(N'dbo'))
              AND NOT EXISTS(SELECT 1 FROM sys.triggers WHERE is_ms_shipped=0 AND is_disabled=0)
              AND DATABASE_PRINCIPAL_ID(N'gmc_s01_writer') IS NULL
              THEN 1 ELSE 0 END;
            """, conn, tx);
        if (!Equals(command.ExecuteScalar(), 1))
            throw new InvalidOperationException("Existing protocol/CT/role/trigger footprint; no implicit repair or retry.");
    }

    internal static void RequireIdle(SqlConnection conn, SqlTransaction? tx = null)
    {
        using var command = new SqlCommand("""
            IF EXISTS(SELECT 1 FROM sys.dm_exec_sessions WHERE is_user_process=1 AND session_id<>@@SPID
              AND database_id=DB_ID()) THROW 51006,'Close other clients of the selected database first',1;
            """, conn, tx);
        command.ExecuteNonQuery();
    }

    // Called after verified backup, before the atomic protocol transaction.
    // ALTER DATABASE options have their own SQL transaction boundaries.
    internal static void PrepareOptions(SqlConnection conn, SqlRuntimeInstallTarget target)
    {
        target.RequireIdentity(conn); RequirePristine(conn); RequireIdle(conn);
        using var command = new SqlCommand("IF NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() " +
            "AND snapshot_isolation_state=1) ALTER DATABASE " + Id(target.Database) + " SET ALLOW_SNAPSHOT_ISOLATION ON; " +
            "IF NOT EXISTS(SELECT 1 FROM sys.change_tracking_databases WHERE database_id=DB_ID()) ALTER DATABASE " +
            Id(target.Database) + " SET CHANGE_TRACKING=ON(CHANGE_RETENTION=7 DAYS,AUTO_CLEANUP=ON);", conn)
            { CommandTimeout = 30 };
        command.ExecuteNonQuery();
    }

    // Transaction and COMMIT belong to the admin CLI, so it can compare original
    // business values before allowing installation to become visible.
    internal static Result Install(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string windowsLogin, string databaseUser, string deployment, Guid epoch, bool prepareLegacyStorage = false)
    {
        if (tx.IsolationLevel != IsolationLevel.ReadCommitted || !ReferenceEquals(tx.Connection, conn) ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) || epoch == Guid.Empty ||
            windowsLogin != target.Server + @"\GmcSmetaS01" || databaseUser != "GmcSmetaS01")
            throw new InvalidOperationException("Exact deployment, epoch and dedicated Windows identity required.");
        target.RequireIdentity(conn, tx); RequireIdle(conn, tx); RequirePristine(conn, tx);
        SqlWriteScopeLocks.Acquire(conn, tx,
            new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]), 0);
        var tables = new List<(int Id, string Name)>();
        using (var command = new SqlCommand("SELECT TOP(513) object_id,name FROM sys.tables " +
            "WHERE is_ms_shipped=0 AND schema_id=SCHEMA_ID(N'dbo') ORDER BY object_id;", conn, tx))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) tables.Add((reader.GetInt32(0), reader.GetString(1)));
        if (tables.Count is < 2 or > 512) throw new InvalidOperationException("Unexpected protected table set.");
        // Quiesce even old clients that do not participate in the protocol lock.
        foreach (var table in tables)
            Execute("SELECT TOP(1) 1 FROM dbo." + Id(table.Name) + " WITH(TABLOCKX,HOLDLOCK);", conn, tx);
        var review = SqlWriteSchemaReview.CaptureRuntimeInstallation(conn, tx, target);
        if (prepareLegacyStorage)
        {
            SqlRuntimeSchemaPreparation.Apply(conn,tx,review);
            review = SqlWriteSchemaReview.CaptureRuntimeInstallation(conn,tx,target);
        }
        SqlWriteSchemaReview.RequireRuntimeInstallShape(review, runtimeOptionsReady: true);

        Execute(SqlWriteProtocolSchema.JournalDdl + SqlWriteGeneratedIds.FixtureColumnDdl +
            "ALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING WITH(TRACK_COLUMNS_UPDATED=OFF);", conn, tx);
        Execute(SqlWriteProtocolSchema.MetadataDdl, conn, tx);
        using (var command = new SqlCommand("""
            INSERT dbo.gmc_write_protocol SELECT 1,2,@epoch,object_id,begin_version
              FROM sys.change_tracking_tables WHERE object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U');
            IF @@ROWCOUNT<>1 THROW 51006,'Missing exact journal generation',1;
            """, conn, tx))
        {
            command.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
            command.ExecuteNonQuery();
        }
        var kinds = SqlWriteProtocolAdmission.RuntimeInstallKinds;
        foreach (var kind in kinds)
        {
            using var command = new SqlCommand("INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,1);", conn, tx);
            command.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = kind;
            command.ExecuteNonQuery();
        }
        using (var command = new SqlCommand("SELECT OBJECT_ID(N'dbo.gmc_write_operations',N'U');", conn, tx))
            tables.Add(((int)command.ExecuteScalar()!, "gmc_write_operations"));
        foreach (var table in tables)
        {
            Execute(table.Name == "gmc_write_operations" ? SqlWriteProtocolSchema.JournalGuardDdl(table.Id) :
                SqlWriteProtocolSchema.GuardDdl(table.Name, table.Id), conn, tx);
            using var command = new SqlCommand("""
                INSERT dbo.gmc_write_guard_manifest SELECT @table,OBJECT_ID(@trigger),
                  HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(OBJECT_ID(@trigger))));
                """, conn, tx);
            command.Parameters.Add("@table", SqlDbType.Int).Value = table.Id;
            command.Parameters.Add("@trigger", SqlDbType.NVarChar, 128).Value = "dbo." + SqlWriteProtocolSchema.TriggerName(table.Id);
            command.ExecuteNonQuery();
        }
        // New SQL login/user only. Never change privileges of an existing identity.
        using (var command = new SqlCommand(UnmappedPrincipalSql, conn, tx))
        {
            command.Parameters.Add("@login", SqlDbType.NVarChar, 128).Value = windowsLogin;
            command.Parameters.Add("@user", SqlDbType.NVarChar, 128).Value = databaseUser;
            if (!Equals(command.ExecuteScalar(), 1)) throw new InvalidOperationException("Runtime identity already mapped; no implicit repair.");
        }
        Execute("CREATE LOGIN " + Id(windowsLogin) + " FROM WINDOWS WITH DEFAULT_DATABASE=" + Id(target.Database) +
            "; CREATE USER " + Id(databaseUser) + " FOR LOGIN " + Id(windowsLogin) + ";", conn, tx);
        using (var command = new SqlCommand(SqlRuntimeSecurity.DeploymentSql, conn, tx))
        {
            command.Parameters.Add("@deployment", SqlDbType.NVarChar, 32).Value = deployment;
            command.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
            command.Parameters.Add("@login", SqlDbType.NVarChar, 128).Value = windowsLogin;
            command.Parameters.Add("@user", SqlDbType.NVarChar, 128).Value = databaseUser;
            command.ExecuteNonQuery();
        }
        using (var command = new SqlCommand { Connection = conn, Transaction = tx })
        {
            command.CommandText = "SELECT CASE WHEN " + SqlWriteProtocolSchema.ActiveTrackingPredicate + " AND (" +
                SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate + ") AND (" +
                SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command) + ") " +
                "AND (SELECT COUNT(*) FROM dbo.gmc_write_guard_manifest)=@count THEN 1 ELSE 0 END;";
            command.Parameters.Add("@count", SqlDbType.Int).Value = tables.Count;
            if (!Equals(command.ExecuteScalar(), 1)) throw new InvalidOperationException("Installed protection/manifest verification failed.");
        }
        return new(deployment, epoch, tables.Count, kinds.Length);
    }

    private static string Id(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
    private static void Execute(string sql, SqlConnection conn, SqlTransaction tx)
    {
        using var command = new SqlCommand(sql, conn, tx) { CommandTimeout = 30 };
        command.ExecuteNonQuery();
    }
}
