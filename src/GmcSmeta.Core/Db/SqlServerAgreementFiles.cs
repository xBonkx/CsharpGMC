using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Immutable signed legal PDFs; document attachments remain independent.</summary>
public static class SqlServerAgreementFiles
{
    public sealed record SignedFile(long Id, string Name, string Path, DateTime CreatedUtc)
    {
        // Only owned history captures the native hash for exact selected-file verification.
        internal string? Hash { get; init; }
        public string Caption => $"{Name} · {CreatedUtc.ToLocalTime():dd.MM.yyyy HH:mm} · ID {Id}";
    }

    // Only metadata is read here, under the card's existing revision fence.
    public static IReadOnlyList<SignedFile> ReadSigned(SqlConnection conn, long objectId, long agreementId)
        => ReadSigned(conn, null, objectId, agreementId, false, default);

    private static IReadOnlyList<SignedFile> ReadSigned(SqlConnection conn, SqlTransaction? tx,
        long objectId, long agreementId, bool includeHash, CancellationToken token)
    {
        using var cmd = new SqlCommand(
            "SELECT f.id,f.original_name,f.file_address,f.created_utc" +
            (includeHash ? ",f.sha256" : "") + " FROM dbo.agreement_files f " +
            "JOIN dbo.agreements a ON a.id=f.agreement_id JOIN dbo.objects o ON o.id=a.object_id " +
            "WHERE a.id=@id AND a.object_id=@object AND a.archived=0 AND o.archived=0 " +
            "AND f.role=N'signed_contract' AND f.signed=1 ORDER BY f.id DESC", conn, tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
        token.ThrowIfCancellationRequested();
        using var registration=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var rows=new List<SignedFile>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            rows.Add(ReadSignedFile(reader,includeHash));
        }
        token.ThrowIfCancellationRequested();
        return rows.AsReadOnly();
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
        var file=ReadVerifiedFile(conn,null,objectId,agreementId,fileId,default);
        var path=file.Path;
        var hash=Convert.FromHexString(file.Hash!);
        if (!string.Equals(path,expectedPath,StringComparison.Ordinal))
            throw new InvalidOperationException("Подписанный PDF изменился. Откройте карточку заново.");
        GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path);
        AgreementPdfIntegrity.Verify(path,hash);
        if (before != SqlServerDatabase.Revision(conn))
            throw new InvalidOperationException("Карточка изменилась во время проверки PDF.");
        return path;
    }

    private static SignedFile ReadSignedFile(System.Data.Common.DbDataReader reader,bool includeHash)
    {
        string? hash=null;
        if(includeHash)
        {
            if(reader.GetValue(4) is not byte[] { Length: 32 } bytes)
                throw new InvalidDataException("Отсутствует нативная контрольная сумма PDF.");
            hash=Convert.ToHexString(bytes);
        }
        return new SignedFile(SqlInteger.ReadInt64(reader,0),reader.GetString(1),reader.GetString(2),
            DateTime.SpecifyKind(reader.GetDateTime(3),DateTimeKind.Utc)) { Hash=hash };
    }

    private static SignedFile ReadVerifiedFile(SqlConnection conn,SqlTransaction? tx,long objectId,long agreementId,
        long? fileId,CancellationToken token)
    {
        using var cmd=new SqlCommand(
            "SELECT TOP(1) f.id,f.original_name,f.file_address,f.created_utc,f.sha256 FROM dbo.agreement_files f " +
            "JOIN dbo.agreements a ON a.id=f.agreement_id JOIN dbo.objects o ON o.id=a.object_id " +
            "WHERE a.id=@id AND a.object_id=@object AND a.archived=0 AND o.archived=0 " +
            "AND f.role=N'signed_contract' AND f.signed=1 AND (@file IS NULL OR f.id=@file) ORDER BY f.id DESC",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
        cmd.Parameters.Add("@file",SqlDbType.BigInt).Value=fileId is long id ? id : DBNull.Value;
        token.ThrowIfCancellationRequested();
        using var registration=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read()) throw new InvalidOperationException("Подписанный PDF не найден.");
        var file=ReadSignedFile(reader,true);
        token.ThrowIfCancellationRequested();
        return file;
    }

    internal sealed record ScopedHistory(ScopedOriginal Original,IReadOnlyList<SignedFile> Files);

    // Owner, history, native hash and feed cursor are from one Snapshot.
    internal static Task<ScopedHistory> CaptureOwnedHistoryAsync(string connection,string nonce,
        long objectId,long agreementId,CancellationToken token=default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            return CaptureHistory(conn,tx,objectId,agreementId,cursor,ct);
        },token);

    internal static ScopedHistory CaptureHistory(SqlConnection conn,SqlTransaction tx,long objectId,long agreementId,
        SqlWriteFeedCursor cursor,CancellationToken token)
    {
        var folder=ReadActiveFolder(conn,tx,agreementId,objectId,false,token);
        var original=new ScopedOriginal(agreementId,objectId,folder,cursor);
        return new ScopedHistory(original,ReadSigned(conn,tx,objectId,agreementId,true,token));
    }

    // Exact chosen immutable version, not the latest file or a global revision.
    // Do not keep a connection or a Snapshot transaction open while hashing the file.
    internal static async Task<string> VerifySelectedOwnedSchema32Async(string connection,string nonce,
        ScopedHistory history,SignedFile selected,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(selected);
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection,nonce);
        var original=history.Original;
        if(original.Cursor.IsPartial || selected.Id<=0 || selected.Hash is not { Length: 64 } ||
            !history.Files.Contains(selected))
            throw new ArgumentException("Выберите точную версию PDF из исходного списка.");

        Task<(SignedFile File,SqlWriteFeedCursor Cursor)> ReadSelected(SqlWriteFeedCursor displayed) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            var folder=ReadActiveFolder(conn,tx,original.AgreementId,original.ObjectId,false,ct);
            if(!string.Equals(folder,original.Folder,StringComparison.Ordinal))
                throw new SqlWriteDependencyException("Папка карточки PDF изменилась.");
            return (ReadVerifiedFile(conn,tx,original.ObjectId,original.AgreementId,selected.Id,ct),cursor);
        },token);

        var before = await ReadSelected(original.Cursor).ConfigureAwait(false);
        if(before.File!=selected) throw new SqlWriteDependencyException("Выбранный PDF изменился.");
        token.ThrowIfCancellationRequested();
        GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(selected.Path);
        // Existing hash verification runs outside the SQL snapshot; no new SQL worker.
        await Task.Run(()=>AgreementPdfIntegrity.Verify(selected.Path,Convert.FromHexString(selected.Hash!)),token)
            .ConfigureAwait(false);
        var after = await ReadSelected(before.Cursor).ConfigureAwait(false);
        if (before.File != selected || after.File != selected)
            throw new SqlWriteDependencyException("Выбранный PDF изменился во время проверки.");
        token.ThrowIfCancellationRequested();
        return selected.Path;
    }

    internal static string IsolatedSignedFolder(string root,long agreementId)
    {
        if(agreementId<=0)throw new ArgumentOutOfRangeException(nameof(agreementId));
        return GmcSmeta.Core.Isolation.IsolatedProfile.RequireUnredirectedProfilePath(root,Path.Combine(root,"workspace","signed-agreements",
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
        var folder=SignedFolder(agreementId,objectFolder);
        PublishPdf(agreementId,sourceFile,folder,pdf=>
        {
            var commitAttempted=false;
            try
            {
                using var conn=SqlServerDatabase.Open(connection);
                using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
                SqlServerWorkspace.CheckRevision(conn,tx,expectedRevision);
                CheckOwner(conn,tx,agreementId,objectId,objectFolder);
                ApplyRegistration(conn,tx,agreementId,pdf);
                SqlServerDatabase.BumpPositionRevision(conn,tx);
                commitAttempted=true;
                tx.Commit();
            }
            catch(Exception error) when(commitAttempted)
            {
                throw new RegistrationUnconfirmedException(pdf.Path,error);
            }
        });
    }

    internal sealed record ScopedOriginal(long AgreementId,long ObjectId,string Folder,SqlWriteFeedCursor Cursor);
    internal sealed record PublishedPdf(string Name,string Path,string Hash);

    internal static Task<ScopedOriginal> CaptureOwnedSchema32Async(string connection,string nonce,
        long objectId,long agreementId,CancellationToken token=default,SqlWriteFeedCursor? displayed=null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            var folder=ReadActiveFolder(conn,tx,agreementId,objectId,false,ct);
            return new ScopedOriginal(agreementId,objectId,folder,cursor);
        },token);

    private static string SignedFolder(long agreementId,string objectFolder)
    {
        if(!GmcSmeta.Core.Isolation.IsolatedProfile.Active && (string.IsNullOrWhiteSpace(objectFolder) || !Path.IsPathFullyQualified(objectFolder)))
            throw new InvalidOperationException("Сначала укажите абсолютную папку документов объекта (локальную или UNC).");
        return GmcSmeta.Core.Isolation.IsolatedProfile.Active
            ? IsolatedSignedFolder(GmcSmeta.Core.Isolation.IsolatedProfile.ProfileRoot,agreementId)
            : Path.GetFullPath(Path.Combine(objectFolder,"Договоры",agreementId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    // Owned synthetic databases never share the ordinary legal PDF archive.
    internal static string OwnedSignedFolder(string connection,string nonce,ScopedOriginal original)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection,nonce);
        if(original.AgreementId<=0 || original.ObjectId<=0 || original.Cursor.IsPartial ||
            string.IsNullOrWhiteSpace(original.Folder) || !Path.IsPathFullyQualified(original.Folder))
            throw new ArgumentException("Некорректная исходная карточка PDF.");
        var catalog=new SqlConnectionStringBuilder(connection).InitialCatalog;
        return Path.GetFullPath(Path.Combine(original.Folder,"Договоры",catalog,"Соглашения",
            original.AgreementId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    internal sealed class RegistrationUnconfirmedException : InvalidOperationException
    {
        internal RegistrationUnconfirmedException(string path,Exception error)
            : base("Регистрация PDF не подтверждена. Файл сохранён: "+path+
                ". Перед повтором проверьте журнал операции и архив.",error) { }
    }

    internal sealed class RegistrationFencedException : InvalidOperationException
    {
        internal RegistrationFencedException(string path)
            : base("Регистрация PDF не выполнена. Копия сохранена: "+path) { }
    }

    // Call on a worker; no connection/transaction is retained while copying.
    // The owner supplies its existing FIFO/reconciliation delegate, retaining
    // the immutable command if acknowledgement is unknown. Never auto-replay.
    internal static void PublishOwnedSchema32(string connection,string nonce,ScopedOriginal original,
        string sourceFile,Guid operation,Guid session,Func<SqlAgreementPdfRegisterCommand,SqlWriteExecutionResult> submit)
    {
        ArgumentNullException.ThrowIfNull(submit);
        var folder=OwnedSignedFolder(connection,nonce,original);
        var confirmed=CaptureOwnedSchema32Async(connection,nonce,original.ObjectId,original.AgreementId,
            displayed:original.Cursor).GetAwaiter().GetResult();
        if(confirmed.Cursor.ProtocolEpoch!=original.Cursor.ProtocolEpoch ||
            !string.Equals(confirmed.Folder,original.Folder,StringComparison.Ordinal))
            throw new SqlWriteDependencyException("Карточка или папка PDF изменились.");
        PublishPdf(original.AgreementId,sourceFile,folder,pdf=>
        {
            var command=SqlAgreementPdfRegisterCommand.Create(connection,nonce,original,pdf,operation,session);
            SqlWriteExecutionResult result;
            try { result=submit(command); }
            catch(Exception error) { throw new RegistrationUnconfirmedException(pdf.Path,error); }
            if(result is not null && SqlWriteReceipt.IsConfirmed(session,command.Intent,result)) return;
            // The submit delegate must already retain unknown journal outcomes.
            // Fail closed at the filesystem boundary even on a foreign conflict.
            if(!SqlWriteReceipt.IsConfirmedNonApplication(session,command.Intent,result,journalOnly:false))
                throw new RegistrationUnconfirmedException(pdf.Path,new InvalidOperationException("Исход SQL COMMIT неизвестен."));
            switch(AttachmentFileRecovery.Disposition(result, queriedJournal:false))
            {
                case AttachmentFileRecovery.Result.FencedKeepCopies:
                    throw new RegistrationFencedException(pdf.Path);
                case AttachmentFileRecovery.Result.BeforeCommitRejected:
                    throw new InvalidOperationException("Регистрация PDF отклонена: "+result!.ErrorType);
            }
            throw new RegistrationUnconfirmedException(pdf.Path,new InvalidOperationException("Исход SQL COMMIT неизвестен."));
        });
    }

    internal static void PublishPdf(long agreementId,string sourceFile,string folder,Action<PublishedPdf> register)
    {
        if(agreementId<=0)throw new ArgumentOutOfRangeException(nameof(agreementId));
        AgreementPdfIntegrity.RequirePdfPath(sourceFile);
        var original=Path.GetFileName(sourceFile);
        if(original.Length==0 || original.Length>255)throw new ArgumentException("Некорректное имя PDF (до 255 символов).");
        var destination=GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(Path.Combine(folder,Guid.NewGuid().ToString("N")+".pdf"));
        if(destination.Length>2000) throw new ArgumentException("Слишком длинный путь PDF (до 2000 символов).");
        FileStream? output=null;
        var createAttempted=false;
        var retainFile=false;
        Exception? failure=null;
        try
        {
            // A missing or unreadable source must not touch the archive. Release the
            // source before SQL; keep the exact copied file locked through registration.
            using(var input=new FileStream(sourceFile,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                GmcSmeta.Core.Isolation.IsolatedProfile.EnsureProfileDirectory(folder);
                var target=GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(destination);
                createAttempted=true;
                output=new FileStream(target,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                input.CopyTo(output);
            }
            output.Flush(flushToDisk:true);
            output.Position=0;
            var hash=AgreementPdfIntegrity.ReadHash(output);
            register(new PublishedPdf(original,destination,Convert.ToHexString(hash)));
            retainFile=true;
        }
        catch(Exception error)
        {
            retainFile=error is RegistrationUnconfirmedException or RegistrationFencedException;
            // A failed CreateNew may have been executed remotely. A path is
            // owned only after we obtain the file handle.
            failure=createAttempted && output is null ? new IOException(
                "Создание PDF не подтверждено. Путь не удалялся; проверьте его состояние: "+
                destination+"\n"+error.Message,error) : error;
        }
        finally
        {
            failure=AttachmentFileRecovery.FinishCopies(
                output is null ? [] : [(destination,output)],
                output is null ? [] : [destination],retainFile,failure,
                path=>File.Delete(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path)));
        }
        if(failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static string ReadActiveFolder(SqlConnection conn,SqlTransaction tx,long agreementId,long objectId,
        bool lockForWrite,CancellationToken token=default)
    {
        var hint=lockForWrite?" WITH(HOLDLOCK)":"";
        using var cmd=new SqlCommand("SELECT o.folder FROM dbo.agreements a"+hint+
            " JOIN dbo.objects o"+hint+" ON o.id=a.object_id "+
            "WHERE a.id=@id AND a.object_id=@object AND a.archived=0 AND o.archived=0",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
        token.ThrowIfCancellationRequested();
        using var registration=SqlReadCancellation.Register(cmd,token);
        var value=SqlReadCancellation.Scalar(cmd,token);
        if(value is not string folder)
            throw new SqlWriteDependencyException("Договор или объект не найден либо архивирован.");
        return folder;
    }

    internal static void CheckOwner(SqlConnection conn,SqlTransaction tx,long agreementId,long objectId,string objectFolder)
    {
        if(!string.Equals(ReadActiveFolder(conn,tx,agreementId,objectId,true),objectFolder,StringComparison.Ordinal))
            throw new SqlWriteDependencyException("Договор, объект или папка изменились. Откройте карточку заново.");
    }

    internal static byte[] ValidatePublishedPdf(PublishedPdf pdf)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        AgreementPdfIntegrity.RequirePdfPath(pdf.Path);
        if(pdf.Name.Length==0 || pdf.Name.Length>255 || pdf.Name!=Path.GetFileName(pdf.Name) || pdf.Path.Length>2000 ||
            !Path.GetExtension(pdf.Name).Equals(".pdf",StringComparison.OrdinalIgnoreCase) || pdf.Hash.Length!=64)
            throw new ArgumentException("Некорректная запись PDF.");
        try { return Convert.FromHexString(pdf.Hash); }
        catch(FormatException ex) { throw new ArgumentException("Некорректный SHA-256 PDF.",ex); }
    }

    // Shared business DML. No revision, connection opening, or filesystem I/O.
    internal static SignedFile ApplyRegistration(SqlConnection conn,SqlTransaction tx,long agreementId,PublishedPdf pdf)
    {
        var hash=ValidatePublishedPdf(pdf);
        using(var duplicate=new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.agreement_files WITH(UPDLOCK,HOLDLOCK) "+
            "WHERE agreement_id=@id AND role=N'signed_contract' AND sha256=@hash",conn,tx))
        {
            duplicate.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
            duplicate.Parameters.Add("@hash",SqlDbType.Binary,32).Value=hash;
            if(SqlInteger.RequireInt64(duplicate.ExecuteScalar())>0)
                throw new InvalidOperationException("Такой PDF уже зарегистрирован у этого договора.");
        }
        using var cmd=new SqlCommand(
            "SET NOCOUNT ON; DECLARE @made TABLE(id bigint NOT NULL); "+
            "INSERT dbo.agreement_files(agreement_id,role,original_name,file_address,sha256,signed) "+
            "OUTPUT INSERTED.id INTO @made VALUES(@id,N'signed_contract',@name,@path,@hash,1); "+
            "SELECT f.id,f.original_name,f.file_address,f.created_utc,f.sha256 FROM dbo.agreement_files f JOIN @made m ON m.id=f.id "+
            "WHERE f.agreement_id=@id AND f.role=N'signed_contract' AND f.signed=1;",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=agreementId;
        cmd.Parameters.Add("@name",SqlDbType.NVarChar,255).Value=pdf.Name;
        cmd.Parameters.Add("@path",SqlDbType.NVarChar,2000).Value=pdf.Path;
        cmd.Parameters.Add("@hash",SqlDbType.Binary,32).Value=hash;
        using var reader=cmd.ExecuteReader();
        if(!reader.Read())throw new DBConcurrencyException("Не удалось зарегистрировать PDF.");
        var actual=ReadSignedFile(reader,includeHash:true);
        if(actual.Id<=0 || actual.Name!=pdf.Name || actual.Path!=pdf.Path || actual.Hash!=pdf.Hash ||
            reader.Read() || reader.NextResult())throw new InvalidDataException("SQL не подтвердил точные данные PDF.");
        return actual;
    }

    internal static void RequireRegisteredPdf(SqlConnection conn,SqlTransaction tx,long agreementId,SignedFile inserted)
    {
        using var cmd=new SqlCommand(
            "SELECT id,original_name,file_address,created_utc,sha256,agreement_id,role,signed "+
            "FROM dbo.agreement_files WHERE id=@file;",conn,tx);
        cmd.Parameters.Add("@file",SqlDbType.BigInt).Value=inserted.Id;
        using var reader=cmd.ExecuteReader();
        if(!MatchesRegisteredPdf(reader,inserted,agreementId))
            throw new SqlWriteDependencyException("Не подтверждены сохранённые данные подписанного PDF.");
    }

    internal static bool MatchesRegisteredPdf(System.Data.Common.DbDataReader reader,SignedFile inserted,long agreementId) =>
        reader.Read() && ReadSignedFile(reader,includeHash:true)==inserted &&
        SqlInteger.ReadInt64(reader,5)==agreementId && reader.GetString(6)=="signed_contract" &&
        reader.GetBoolean(7) && !reader.Read() && !reader.NextResult();
}
