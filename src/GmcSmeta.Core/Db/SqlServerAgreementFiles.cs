using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Immutable signed legal PDFs; document attachments remain independent.</summary>
public static class SqlServerAgreementFiles
{
    public sealed record SignedFile(long Id, string Name, string Path, DateTime CreatedUtc)
    {
        public string Caption => $"{Name} · {CreatedUtc.ToLocalTime():dd.MM.yyyy HH:mm} · ID {Id}";
    }

    // Only metadata is read here, under the card's existing revision fence.
    public static IReadOnlyList<SignedFile> ReadSigned(SqlConnection conn, long objectId, long agreementId)
    {
        using var cmd = new SqlCommand(
            "SELECT f.id,f.original_name,f.file_address,f.created_utc FROM dbo.agreement_files f " +
            "JOIN dbo.agreements a ON a.id=f.agreement_id JOIN dbo.objects o ON o.id=a.object_id " +
            "WHERE a.id=@id AND a.object_id=@object AND a.archived=0 AND o.archived=0 " +
            "AND f.role=N'signed_contract' AND f.signed=1 ORDER BY f.id DESC", conn);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
        using var reader=cmd.ExecuteReader();
        var rows=new List<SignedFile>();
        while(reader.Read())
            rows.Add(new(SqlInteger.ReadInt64(reader,0),reader.GetString(1),reader.GetString(2),
                DateTime.SpecifyKind(reader.GetDateTime(3),DateTimeKind.Utc)));
        return rows;
    }

    public static string Latest(SqlConnection conn,long agreementId)
    {
        using var cmd=new SqlCommand("SELECT TOP(1) file_address FROM dbo.agreement_files WHERE agreement_id=@id AND role=N'signed_contract' AND signed=1 ORDER BY id DESC",conn);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
        return cmd.ExecuteScalar() as string??"";
    }

    public static string VerifyLatest(string connection, long objectId, long agreementId,
        string expectedPath, string expectedRevision) =>
        Verify(connection, objectId, agreementId, null, expectedPath, expectedRevision);

    public static string VerifySelected(string connection, long objectId, long agreementId,
        SignedFile selected, string expectedRevision)
    {
        if (selected.Id <= 0) throw new ArgumentException("Некорректный ID файла.");
        return Verify(connection, objectId, agreementId, selected.Id, selected.Path, expectedRevision);
    }

    /// <summary>Verify the exact published file, not user-editable shell input.
    /// SHA-256 confirms content integrity, not a cryptographic signature.</summary>
    private static string Verify(string connection, long objectId, long agreementId, long? fileId,
        string expectedPath, string expectedRevision)
    {
        using var conn = SqlServerDatabase.Open(connection);
        var before = SqlServerDatabase.Revision(conn);
        if (string.IsNullOrWhiteSpace(before) || before != expectedRevision)
            throw new InvalidOperationException("Карточка изменилась. Откройте её заново.");
        string path;
        byte[] hash;
        using (var cmd = new SqlCommand(
            "SELECT TOP(1) f.file_address,f.sha256 FROM dbo.agreement_files f " +
            "JOIN dbo.agreements a ON a.id=f.agreement_id JOIN dbo.objects o ON o.id=a.object_id " +
            "WHERE a.id=@id AND a.object_id=@object AND a.archived=0 AND o.archived=0 " +
            "AND f.role=N'signed_contract' AND f.signed=1 AND (@file IS NULL OR f.id=@file) ORDER BY f.id DESC", conn))
        {
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
            cmd.Parameters.Add("@file",SqlDbType.BigInt).Value=fileId is long id ? id : DBNull.Value;
            using var reader=cmd.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Подписанный PDF не найден.");
            path=reader.GetString(0);
            hash=(byte[])reader.GetValue(1);
        }
        if (!string.Equals(path,expectedPath,StringComparison.Ordinal))
            throw new InvalidOperationException("Подписанный PDF изменился. Откройте карточку заново.");
        GmcSmeta.Core.Demo.DemoMode.ProfilePath(path);
        AgreementPdfIntegrity.Verify(path,hash);
        if (before != SqlServerDatabase.Revision(conn))
            throw new InvalidOperationException("Карточка изменилась во время проверки PDF.");
        return path;
    }

    internal static string DemoSignedFolder(string root,long agreementId)
    {
        if(agreementId<=0)throw new ArgumentOutOfRangeException(nameof(agreementId));
        return GmcSmeta.Core.Demo.DemoMode.RequireUnredirectedProfilePath(root,Path.Combine(root,"workspace","signed-agreements",
            agreementId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    public static void AddSignedPdf(string connection,long agreementId,string sourceFile,string expectedRevision)
    {
        SqlServerWorkspace.RequirePilotDatabase(connection);
        AgreementPdfIntegrity.RequirePdfPath(sourceFile);
        var original=Path.GetFileName(sourceFile);
        if (original.Length > 255) throw new ArgumentException("Слишком длинное имя PDF (до 255 символов).");
        long objectId;
        string objectFolder;
        // Release the preflight connection before touching the filesystem.
        // The original revision and folder are checked again in the write transaction.
        using(var conn=SqlServerDatabase.Open(connection))
        {
            var before=SqlServerDatabase.Revision(conn);
            if (string.IsNullOrWhiteSpace(before) || before != expectedRevision)
                throw new InvalidOperationException("Карточка изменилась. Откройте её заново.");
            using(var owner=new SqlCommand(
                "SELECT a.object_id FROM dbo.agreements a JOIN dbo.objects o ON o.id=a.object_id " +
                "WHERE a.id=@id AND a.archived=0 AND o.archived=0",conn))
            {
                owner.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
                objectId=SqlInteger.RequireInt64(owner.ExecuteScalar()??throw new InvalidOperationException("Договор не найден."));
            }
            objectFolder=SqlServerWorkspace.ReadObject(conn,objectId).Folder;
        }
        if(!GmcSmeta.Core.Demo.DemoMode.Active && (string.IsNullOrWhiteSpace(objectFolder) || !Path.IsPathFullyQualified(objectFolder)))
            throw new InvalidOperationException("Сначала укажите абсолютную папку документов объекта (локальную или UNC).");
        var folder=GmcSmeta.Core.Demo.DemoMode.Active
            ? DemoSignedFolder(GmcSmeta.Core.Demo.DemoMode.ProfileRoot,agreementId)
            : Path.GetFullPath(Path.Combine(objectFolder,"Договоры",agreementId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var destination=GmcSmeta.Core.Demo.DemoMode.ProfilePath(Path.Combine(folder,Guid.NewGuid().ToString("N")+".pdf"));
        if(destination.Length>2000) throw new ArgumentException("Слишком длинный путь PDF (до 2000 символов).");
        GmcSmeta.Core.Demo.DemoMode.EnsureProfileDirectory(folder);
        var ownedFile=false;
        var commitAttempted=false;
        try
        {
            byte[] hash;
            using(var input=new FileStream(sourceFile,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=new FileStream(GmcSmeta.Core.Demo.DemoMode.ProfilePath(destination),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
            {
                ownedFile=true;
                input.CopyTo(output);
                output.Flush(flushToDisk:true);
                output.Position=0;
                hash=AgreementPdfIntegrity.ReadHash(output);
            }
            // Both the transaction and its connection must be disposed inside
            // the unknown-COMMIT boundary: provider cleanup can also fail.
            using var conn=SqlServerDatabase.Open(connection);
            using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
            SqlServerWorkspace.CheckRevision(conn,tx,expectedRevision);
            using(var check=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.agreements a WITH(UPDLOCK,HOLDLOCK) JOIN dbo.objects o WITH(UPDLOCK,HOLDLOCK) ON o.id=a.object_id WHERE a.id=@id AND a.object_id=@object AND a.archived=0 AND o.archived=0 AND o.folder=@folder",conn,tx))
            {
                check.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
                check.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
                check.Parameters.Add("@folder",SqlDbType.NVarChar,-1).Value=objectFolder;
                if(SqlInteger.RequireInt64(check.ExecuteScalar())!=1)throw new InvalidOperationException("Договор, объект или папка изменились. Откройте карточку заново.");
            }
            using(var duplicate=new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.agreement_files WITH(UPDLOCK,HOLDLOCK) " +
                "WHERE agreement_id=@id AND role=N'signed_contract' AND sha256=@hash",conn,tx))
            {
                duplicate.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
                duplicate.Parameters.Add("@hash",SqlDbType.Binary,32).Value=hash;
                if(SqlInteger.RequireInt64(duplicate.ExecuteScalar())>0)
                    throw new InvalidOperationException("Такой PDF уже зарегистрирован у этого договора.");
            }
            using(var cmd=new SqlCommand("INSERT dbo.agreement_files(agreement_id,role,original_name,file_address,sha256,signed) VALUES(@id,N'signed_contract',@name,@path,@hash,1)",conn,tx))
            {
                cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
                cmd.Parameters.Add("@name",SqlDbType.NVarChar,255).Value=original;
                cmd.Parameters.Add("@path",SqlDbType.NVarChar,2000).Value=destination;
                cmd.Parameters.Add("@hash",SqlDbType.Binary,32).Value=hash;
                if(cmd.ExecuteNonQuery()!=1)throw new DBConcurrencyException("Не удалось зарегистрировать PDF.");
            }
            SqlServerDatabase.BumpPositionRevision(conn,tx);
            commitAttempted=true;
            tx.Commit();
        }
        catch(Exception error)
        {
            // Unknown COMMIT: do not delete a file which SQL may reference.
            if(commitAttempted)
                throw new InvalidOperationException("Регистрация PDF не подтверждена. Файл сохранён: "+destination+
                    ". Перед повтором откройте карточку заново и проверьте архив.",error);
            if(ownedFile)
            {
                try { File.Delete(GmcSmeta.Core.Demo.DemoMode.ProfilePath(destination)); }
                catch(Exception cleanup)
                {
                    throw new IOException("Регистрация отменена, но не удалось убрать незарегистрированную копию: "+
                        destination,new AggregateException(error,cleanup));
                }
            }
            throw;
        }
    }
}
