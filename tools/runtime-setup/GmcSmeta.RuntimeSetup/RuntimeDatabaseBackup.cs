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
        using var cmd=BackupCommand(conn,database,backup);
        cmd.CommandText+=" RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM;";
        cmd.ExecuteNonQuery();return backup;
    }

    // SQL Server 2017 does not support InstanceDefaultBackupPath. The
    // separately approved office operation uses only its explicit, local,
    // new backup file under the actual approved SQL service backup folder.
    internal static string RequireNewOfficePath(string? requested,string database,string deployment)
    {
        if(database!=SqlSchemaCompatibility.ApprovedCutoverDatabase ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) ||
            requested is null || !Path.IsPathFullyQualified(requested))
            throw new InvalidOperationException("Explicit new office rollback backup path required.");
        var directory=RequireExistingOfficeDirectory(@"E:\sql\MSSQL14.SQLEXPRESS\MSSQL\Backup");
        var expected=Path.Combine(directory,database+"_before_s01_"+deployment+".bak");
        if(!string.Equals(Path.GetFullPath(requested),expected,StringComparison.OrdinalIgnoreCase) ||
            Directory.EnumerateFileSystemEntries(directory,Path.GetFileName(expected)).Any())
            throw new InvalidOperationException("Office rollback backup must use the exact approved new filename; never overwrite existing media.");
        // Do not mistake denied access for a missing file. FileNotFound alone
        // is the expected result; the directory and its parents were checked.
        try { _=File.GetAttributes(expected); }
        catch(FileNotFoundException) { return expected; }
        throw new InvalidOperationException("Office rollback backup destination already exists; no append or overwrite.");
    }

    internal static string RequireExistingOfficeDirectory(string? requested)
    {
        if(requested is null || !Path.IsPathFullyQualified(requested) || requested.Length<3 ||
            !char.IsAsciiLetter(requested[0]) || requested[1]!=':' || requested[2] is not ('\\' or '/') || requested.AsSpan(2).Contains(':'))
            throw new InvalidOperationException("Use an existing absolute local office evidence directory.");
        var directory=Path.GetFullPath(requested);
        if(new DriveInfo(Path.GetPathRoot(directory)!).DriveType!=DriveType.Fixed)
            throw new InvalidOperationException("Use a local fixed drive for native inspection evidence.");
        for(var parent=new DirectoryInfo(directory);parent is not null;parent=parent.Parent)
            if((File.GetAttributes(parent.FullName)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new InvalidOperationException("Evidence directory must exist and must not be redirected.");
        return directory;
    }

    internal sealed record OfficeBackup(string Path,Guid BackupSetGuid);
    internal static OfficeBackup CreateOffice(SqlConnection conn,string server,string database,Guid databaseGuid,
        Guid familyGuid,string deployment,string requested,Action requireIdentity)
    {
        requireIdentity();SqlRuntimeInstaller.RequireIdle(conn);
        var backup=RequireNewOfficePath(requested,database,deployment);
        using var cmd=BackupCommand(conn,database,backup);
        cmd.ExecuteNonQuery();
        cmd.CommandText="RESTORE HEADERONLY FROM DISK=@file;";
        Guid set;
        using(var reader=cmd.ExecuteReader())
        {
            if(!reader.Read() || !Equals(reader["ServerName"],server) || !Equals(reader["DatabaseName"],database) ||
                Convert.ToInt32(reader["Position"])!=1 || Convert.ToInt32(reader["BackupType"])!=1 ||
                !Equals(reader["BindingID"],databaseGuid) || !Equals(reader["FamilyGUID"],familyGuid) ||
                !Equals(reader["IsCopyOnly"],true) || !Equals(reader["HasBackupChecksums"],true) ||
                !Equals(reader["IsDamaged"],false) || !Equals(reader["IsSingleUser"],true) ||
                reader["BackupSetGUID"] is not Guid identity || identity==Guid.Empty || reader.Read() || reader.NextResult())
                throw new InvalidOperationException("New office rollback media must contain one exact full COPY_ONLY/CHECKSUM backup of the frozen native source.");
            set=identity;
        }
        cmd.CommandText="RESTORE VERIFYONLY FROM DISK=@file WITH FILE=1,CHECKSUM;";
        cmd.ExecuteNonQuery();requireIdentity();return new(backup,set);
    }

    private static SqlCommand BackupCommand(SqlConnection conn,string database,string backup)
    {
        var cmd=new SqlCommand("BACKUP DATABASE ["+database.Replace("]","]]")+
            "] TO DISK=@file WITH COPY_ONLY,CHECKSUM;",conn){CommandTimeout=1800};
        cmd.Parameters.Add("@file",System.Data.SqlDbType.NVarChar,4000).Value=backup;
        return cmd;
    }
}
