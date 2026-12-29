using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Explicit administrative capability for one existing local test database.</summary>
internal sealed class SqlRuntimeInstallTarget
{
    internal string ConnectionString { get; }
    internal string Server { get; }
    internal string Database { get; }
    internal Guid DatabaseGuid { get; }

    internal SqlRuntimeInstallTarget(string connectionString, string server, string database, Guid databaseGuid)
    {
        var target = new SqlConnectionStringBuilder(connectionString);
        SqlRuntimeAdmission.LaunchBinding.ValidateTransport(target);
        if (SqlRuntimeAdmission.Active || databaseGuid == Guid.Empty ||
            !string.Equals(server, Environment.MachineName, StringComparison.Ordinal) ||
            !string.Equals(target.InitialCatalog, database, StringComparison.Ordinal) ||
            !database.StartsWith("GmcSmetaPilot_", StringComparison.Ordinal) ||
            database.Contains("Cutover", StringComparison.OrdinalIgnoreCase) ||
            target.DataSource is not ("localhost" or "tcp:localhost,1433") || !target.IntegratedSecurity ||
            !string.IsNullOrEmpty(target.UserID) || !string.IsNullOrEmpty(target.Password))
            throw new InvalidOperationException("Exact local test database, GUID and Windows administrator required.");
        Server = server; Database = database; DatabaseGuid = databaseGuid;
        target.Pooling = false; target.Enlist = false; target.ConnectRetryCount = 0;
        target.ConnectTimeout = 10; target.ApplicationName = "GMC approved S-01 installation";
        ConnectionString = target.ConnectionString;
    }

    internal void RequireIdentity(SqlConnection connection, SqlTransaction? transaction = null) =>
        RequireExactAdministrator(connection,transaction,Server,Database,DatabaseGuid);

    internal static void RequireExactAdministrator(SqlConnection connection,SqlTransaction? transaction,
        string server,string database,Guid databaseGuid)
    {
        using var command = new SqlCommand("""
            SELECT CASE WHEN CONVERT(varbinary(256),@@SERVERNAME)=CONVERT(varbinary(256),@server)
              AND CONVERT(varbinary(256),DB_NAME())=CONVERT(varbinary(256),@database)
              AND EXISTS(SELECT 1 FROM sys.database_recovery_status
                WHERE database_id=DB_ID() AND database_guid=@guid)
              AND IS_SRVROLEMEMBER(N'sysadmin')=1
              AND ORIGINAL_LOGIN()=SUSER_SNAME()
              AND CONVERT(int,SERVERPROPERTY('IsLocalDB'))=0
              AND EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID()
                AND state=0 AND is_read_only=0 AND compatibility_level>=130)
              THEN 1 ELSE 0 END;
            """, connection, transaction) { CommandTimeout = 10 };
        command.Parameters.Add("@server", SqlDbType.NVarChar, 128).Value = server;
        command.Parameters.Add("@database", SqlDbType.NVarChar, 128).Value = database;
        command.Parameters.Add("@guid", SqlDbType.UniqueIdentifier).Value = databaseGuid;
        if (!Equals(command.ExecuteScalar(), 1))
            throw new InvalidOperationException("Installation server/database/GUID/admin identity mismatch.");
    }
}
