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

    private readonly bool officeMaintenance;

    internal SqlRuntimeInstallTarget(string connectionString, string server, string database, Guid databaseGuid)
        : this(ValidateLocalTest(connectionString,server,database,databaseGuid),server,database,databaseGuid,false) { }

    private static SqlConnectionStringBuilder ValidateLocalTest(string connectionString,string server,string database,Guid databaseGuid)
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
        return target;
    }

    private SqlRuntimeInstallTarget(SqlConnectionStringBuilder target,string server,string database,Guid databaseGuid,bool officeMaintenance)
    {
        this.officeMaintenance=officeMaintenance;
        Server = server; Database = database; DatabaseGuid = databaseGuid;
        target.Pooling = false; target.Enlist = false; target.ConnectRetryCount = 0;
        target.ConnectTimeout = 10; target.ApplicationName = "GMC approved S-01 installation";
        ConnectionString = target.ConnectionString;
    }

    // This capability is useful only inside the separately approved retained
    // SINGLE_USER office session. The ordinary local-test constructor is unchanged.
    internal static SqlRuntimeInstallTarget ForApprovedOfficeMaintenance(string connectionString,string server,string database,Guid databaseGuid) =>
        new(ValidateApprovedOfficeTransport(connectionString,server,database,databaseGuid,requireMaintenanceHost:true),
            server,database,databaseGuid,true);

    private static SqlConnectionStringBuilder ValidateApprovedOfficeTransport(string connectionString,string server,string database,
        Guid databaseGuid,bool requireMaintenanceHost)
    {
        var target=new SqlConnectionStringBuilder(connectionString);
        SqlRuntimeAdmission.LaunchBinding.ValidateTransport(target);
        if(SqlRuntimeAdmission.Active || databaseGuid==Guid.Empty || server!=@"DIMA\SQLEXPRESS" ||
            (requireMaintenanceHost && !string.Equals(Environment.MachineName,"DIMA",StringComparison.OrdinalIgnoreCase)) ||
            database!=SqlSchemaCompatibility.ApprovedCutoverDatabase || target.InitialCatalog!=database ||
            !string.Equals(target.DataSource,SqlSchemaCompatibility.ApprovedCutoverDnsSource,StringComparison.OrdinalIgnoreCase) ||
            !target.IntegratedSecurity || !string.IsNullOrEmpty(target.UserID) || !string.IsNullOrEmpty(target.Password) ||
            target.Authentication!=SqlAuthenticationMethod.NotSpecified)
            throw new InvalidOperationException("Exact approved office administrative maintenance target required.");
        return target;
    }

    // Access-only proof never yields an installation target: the approved
    // existing OFFICE role preparation may run outside SINGLE_USER, but it
    // cannot use that fact to install a protocol or change business rows.
    internal static void RequireApprovedOfficeAccessIdentity(SqlConnection connection,SqlTransaction transaction,
        string server,string database,Guid databaseGuid)
    {
        _=ValidateApprovedOfficeTransport(connection.ConnectionString,server,database,databaseGuid,requireMaintenanceHost:false);
        RequireExactAdministrator(connection,transaction,server,database,databaseGuid);
        SqlRuntimeInstaller.RequireIdle(connection,transaction);
    }

    internal void RequireIdentity(SqlConnection connection,SqlTransaction? transaction=null)
    {
        RequireExactAdministrator(connection,transaction,Server,Database,DatabaseGuid);
        if(!officeMaintenance)return;
        using var q=new SqlCommand("SELECT CASE WHEN EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND user_access=1 AND is_auto_update_stats_async_on=0) THEN 1 ELSE 0 END;",connection,transaction){CommandTimeout=10};
        if(!Equals(q.ExecuteScalar(),1))throw new InvalidOperationException("Office protocol installation requires the retained SINGLE_USER maintenance session.");
        SqlRuntimeInstaller.RequireIdle(connection,transaction);
    }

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
