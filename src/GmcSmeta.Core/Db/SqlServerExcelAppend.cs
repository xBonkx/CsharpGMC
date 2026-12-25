using System.Data;
using RootTarget = GmcSmeta.Core.Db.SqlKpCopyUndoSql.RootAppendTarget;
using System.Globalization;
using System.IO;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Append parsed Excel sections into an existing, unlocked SQL Server estimate.
/// Never changes/removes an existing section or position; checks revision and imported
/// block fingerprints. All new sections and rows are written in one transaction.
/// </summary>
public static class SqlServerExcelAppend
{
    public static SqlServerDatabase.SaveResult Append(string connectionString, long contractId,
        string sourceFile, IReadOnlyList<ExcelImportBlock> blocks, string expectedRevision,
        CancellationToken cancellationToken = default, CellWriteBaseline? documentBaseline = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (contractId is <= 0 or > int.MaxValue || blocks is null || blocks.Count == 0)
            return SqlServerDatabase.SaveResult.Fail("Нет выбранных блоков Excel.", expectedRevision);
        var keys = ValidateInput(sourceFile, blocks, cancellationToken);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var revision = SqlServerDatabase.LockRevision(conn, tx);
        if (revision is null)
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        var before = SqlServerDatabase.RequireDocumentBaseline(conn, tx, (int)contractId,
            expectedRevision, revision, documentBaseline);
        var objectId = ApplyInTransaction(conn, tx, contractId, blocks, keys, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, (int)contractId,
            expectedRevision, revision, updated, before);
        // A trailing revision trigger must not invalidate the imported
        // graph after its only verification.
        SqlServerExcelPositionBatch.Verify(conn, tx, cancellationToken);
        VerifyAppendOwner(conn, tx, contractId, objectId);
        cancellationToken.ThrowIfCancellationRequested(); // still before COMMIT
        try { tx.Commit(); }
        catch (Exception ex)
        {
            throw new InvalidOperationException("COMMIT импорта не подтверждён. Перед повтором обновите КП и проверьте добавленные разделы.", ex);
        }
        return receipt;
    }

    internal static IReadOnlyList<string> ValidateInput(string sourceFile, IReadOnlyList<ExcelImportBlock> blocks,
        CancellationToken cancellationToken)
    {
        if (blocks is null || blocks.Count == 0) throw new ArgumentException("Нет выбранных блоков Excel.");
        if (blocks.Sum(b => (long)b.PositionCount) > 100_000)
            throw new ArgumentException("Слишком много позиций в одном импорте.");
        foreach (var b in blocks) SqlServerExcelPositionBatch.ValidateBlock(b, cancellationToken);
        // A sheet may contain several estimates; retain the established row-span key.
        var keys = blocks.Select(b => Fingerprint(sourceFile, b)).ToArray();
        if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Length)
            throw new InvalidOperationException("Одни и те же строки Excel выбраны дважды.");
        cancellationToken.ThrowIfCancellationRequested();
        return Array.AsReadOnly(keys);
    }

    internal static void RequireAudit(SqlConnection conn,SqlTransaction tx,long contractId,long objectId,
        IReadOnlyList<string> keys,long? retainedAuditId,CancellationToken cancellationToken)
    {
        using (var already = new SqlCommand(
            @"SELECT details,id,entity_id,object_id,entity,action FROM dbo.change_log " + (tx.IsolationLevel==IsolationLevel.Snapshot ? "" : "WITH (UPDLOCK,HOLDLOCK)") + @"
              WHERE contract_id=@contract AND entity=N'contract' AND action=N'excel_append'", conn, tx))
        {
            already.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            // Retain only the submitted keys, not every historical append.
            // Keep the existing ordinal-ignore-case comparison (not SQL collation).
            var signatures = keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var maxLength = signatures.Max(s => s.Length);
            using var cancellation = SqlReadCancellation.Register(already, cancellationToken);
            using var reader = SqlReadCancellation.ExecuteReader(already, cancellationToken);
            var retained = false;
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                // An ordinal-ignore-case equal string must have the same UTF-16 length.
                // Avoid materializing unrelated oversized audit details.
                if (reader.IsDBNull(0) ? signatures.Contains("") :
                    reader.GetChars(0, 0, null, 0, 0) <= maxLength && signatures.Contains(reader.GetString(0)))
                {
                    if (retainedAuditId is not > 0 || keys.Count != 1 || retained ||
                        reader.IsDBNull(0) || reader.GetString(0) != keys[0] ||
                        SqlInteger.ReadInt64(reader,1) != retainedAuditId || SqlInteger.ReadInt64(reader,2) != contractId ||
                        SqlInteger.ReadInt64(reader,3) != objectId || reader.GetString(4) != "contract" ||
                        reader.GetString(5) != "excel_append")
                        throw new InvalidOperationException("Этот Excel-блок уже был добавлен в данное КП.");
                    retained = true;
                }
            }
            if (retainedAuditId.HasValue && !retained)
                throw new DBConcurrencyException("Не подтверждена прежняя запись истории блока Excel.");
        }

    }

    // Both the legacy revision wrapper and the scoped adapter verify the staged
    // graph once after their last write (revision or scoped journal), before COMMIT.
    internal static long ApplyInTransaction(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<ExcelImportBlock> blocks, IReadOnlyList<string> keys, CancellationToken cancellationToken, long? retainedAuditId = null, bool captureAudit = false, string? newCatalogSeek = null,RootTarget[]? targets=null,string? existingSourceHash=null,SqlServerExcelPositionBatch.ExternalParent[]? externalParents=null)
    {
        if (!ReferenceEquals(tx.Connection, conn) || blocks.Count != keys.Count || blocks.Count == 0)
            throw new InvalidOperationException("Exact append payload and active caller transaction required.");
        cancellationToken.ThrowIfCancellationRequested();
        var objectId = ReadAppendOwner(conn, tx, contractId);
        RequireAudit(conn,tx,contractId,objectId,keys,retainedAuditId,cancellationToken);

        SqlServerExcelPositionBatch.CreateStaging(conn, tx);
        using var table = SqlServerExcelPositionBatch.NewTable();
        var addedRoots = 0;
        var nextIndex = 0;
        long bufferedTextChars = 0;
        if(targets is not null && (blocks.Count!=1 || !captureAudit && !retainedAuditId.HasValue))
            throw new InvalidOperationException("Expected one protected mixed append.");
        var order=targets is not null && targets.All(t=>t.Id>0) ? 0 : ReadNextSectionOrder(conn,tx,contractId,writing:true);
        // New Excel sections always have new ids; existing sections and
        // contract-level financial settings are never overwritten.
        foreach (var b in blocks)
            addedRoots = checked(addedRoots + SqlServerExcelPositionBatch.AddSections(
                conn, tx, table, contractId, b, ref order, ref nextIndex, ref bufferedTextChars, importSmr: false, cancellationToken,targets,existingSourceHash,externalParents));
        SqlServerExcelPositionBatch.Write(conn, tx, table, nextIndex, addedRoots, cancellationToken, newCatalogSeek,mixedExisting:targets is not null,externalParents:externalParents);
        RecordAudit(conn,tx,contractId,objectId,keys,cancellationToken,retainedAuditId,captureAudit);
        return objectId;
    }

    internal static int ReadNextSectionOrder(SqlConnection conn,SqlTransaction tx,long contractId,bool writing)
    {
        using var cmd=new SqlCommand("SELECT COALESCE(MAX([order]),-1)+1 FROM dbo.systems "+(writing ? "WITH (UPDLOCK,HOLDLOCK) " : "")+
            "WHERE contract_id=@id",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        return SqlInteger.RequireInt32(cmd.ExecuteScalar());
    }

    // Capture the real generated change_log ID as payload. SELECT INTO can
    // inherit the IDENTITY property even with an optimized-away cross join;
    // the witness must never allocate its own ID or enable IDENTITY_INSERT.
    // Match the native audit types, including nullable owner IDs and full text.
    internal const string AppendAuditStagingSql = """
        CREATE TABLE #excel_append_audit(
            id bigint NOT NULL, ts datetime2(7) NOT NULL, [user] nvarchar(64) COLLATE DATABASE_DEFAULT NOT NULL,
            entity nvarchar(32) COLLATE DATABASE_DEFAULT NOT NULL, entity_id bigint NULL,
            action nvarchar(32) COLLATE DATABASE_DEFAULT NOT NULL, details nvarchar(max) COLLATE DATABASE_DEFAULT NOT NULL,
            contract_id bigint NULL, object_id bigint NULL);
        """;

    internal static void RecordAudit(SqlConnection conn,SqlTransaction tx,long contractId,long objectId,
        IReadOnlyList<string> keys,CancellationToken cancellationToken,long? retainedAuditId,bool captureAudit)
    {
        if (captureAudit)
        {
            if (keys.Count != 1 || retainedAuditId.HasValue) throw new InvalidOperationException("Expected one new audit witness.");
            using var staging = new SqlCommand(AppendAuditStagingSql,conn,tx);
            staging.ExecuteNonQuery();
        }
        var auditBatches = retainedAuditId.HasValue ? Enumerable.Empty<IReadOnlyList<SqlBatchCommand>>() :
            BuildAuditBatches(keys, contractId, objectId, Environment.UserName, cancellationToken,captureAudit);
        foreach (var batch in auditBatches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The provider batches the transport only. Each marker keeps its
            // original INSERT/trigger and exact affected-row proof. An error
            // or any non-one count aborts the caller's whole transaction.
            if (SqlDmlCount.ExecuteBatch(conn, tx, batch).Any(count => count != 1))
                throw new DBConcurrencyException("Не записано подтверждение добавления Excel.");
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    private const int AuditBatchLimit = 128; // SqlDmlCount.ExecuteBatch provider bound
    internal static IEnumerable<IReadOnlyList<SqlBatchCommand>> BuildAuditBatches(
        IReadOnlyList<string> keys, long contractId, long objectId, string user, CancellationToken token,bool captureAudit = false)
    {
        user = user[..Math.Min(64, user.Length)];
        for (var i = 0; i < keys.Count;)
        {
            var batch = new List<SqlBatchCommand>();
            long textChars = 0;
            do
            {
                token.ThrowIfCancellationRequested();
                var key = keys[i];
                var width = (long)key.Length + user.Length;
                // Staging permits one wide row by itself. Use the same rule
                // for this audit marker; never truncate a duplicate-check key.
                if (batch.Count != 0 && textChars + width > SqlServerExcelPositionBatch.StagingBufferTextChars)
                    break;
                var log = new SqlBatchCommand(
                    @"INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                      " + (captureAudit ? "OUTPUT INSERTED.id,INSERTED.ts,INSERTED.[user],INSERTED.entity,INSERTED.entity_id,INSERTED.action,INSERTED.details,INSERTED.contract_id,INSERTED.object_id INTO #excel_append_audit(id,ts,[user],entity,entity_id,action,details,contract_id,object_id) " : "") +
                    "VALUES (SYSDATETIME(),@user,N'contract',@contract,N'excel_append',@details,@contract,@obj)");
                log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = user;
                log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
                log.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
                log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = key;
                batch.Add(log);
                textChars += width;
                i++;
            } while (i < keys.Count && batch.Count < AuditBatchLimit);
            yield return batch;
        }
    }

    private static void VerifyAppendOwner(SqlConnection conn, SqlTransaction tx, long contractId, long objectId)
    {
        if (ReadAppendOwner(conn, tx, contractId) != objectId)
            throw new DBConcurrencyException("КП перемещено в другой объект во время импорта.");
    }

    private static long ReadAppendOwner(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        SqlServerWorkspace.RequireKpActive(conn, tx, contractId);
        using (var document = new SqlCommand(
            @"SELECT c.object_id,c.locked,o.archived FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)
              JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id WHERE c.id=@contract AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            document.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var reader = document.ExecuteReader();
            if (!reader.Read()) throw new ArgumentException("Документ отсутствует.");
            var objectId = SqlInteger.ReadInt64(reader, 0);
            if (SqlFlag.Read(reader, 1))
                throw new InvalidOperationException("Подписанное КП заблокировано для импорта.");
            if (SqlFlag.Read(reader, 2))
                throw new InvalidOperationException("Нельзя импортировать в архивный объект.");
            return objectId;
        }
    }

    private static string Fingerprint(string path, ExcelImportBlock b) =>
        "ExcelAppend|" + Path.GetFileName(path).Replace("|", "_").ToLowerInvariant() +
        "|" + b.Sheet.Replace("|", "_").ToLowerInvariant() +
        "|" + b.FirstRow.ToString(CultureInfo.InvariantCulture) +
        "-" + b.LastRow.ToString(CultureInfo.InvariantCulture);
}
