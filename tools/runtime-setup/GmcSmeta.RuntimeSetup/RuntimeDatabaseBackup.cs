using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class RuntimeDatabaseBackup
{
    internal static string Create(SqlConnection conn,string database,Action requireIdentity,string stamp)
    {
        requireIdentity(); SqlRuntimeInstaller.RequireIdle(conn);
        using var path = new SqlCommand("SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'));",conn);
        var directory = path.ExecuteScalar() as string;
        if (string.IsNullOrWhiteSpace(directory)) throw new InvalidOperationException("Missing SQL backup path.");
        var backup = Path.Combine(directory, database + "_before_s01_" + stamp + ".bak");
        using var cmd = new SqlCommand("BACKUP DATABASE [" + database.Replace("]","]]") +
            "] TO DISK=@file WITH COPY_ONLY,CHECKSUM; RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM;",conn)
            { CommandTimeout=1800 };
        cmd.Parameters.Add("@file",System.Data.SqlDbType.NVarChar,4000).Value=backup;
        cmd.ExecuteNonQuery(); return backup;
    }
}
