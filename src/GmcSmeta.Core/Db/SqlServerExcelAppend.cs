using System.Data;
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
        ApplyInTransaction(conn, tx, contractId, blocks, keys, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, (int)contractId,
            expectedRevision, revision, updated, before);
        cancellationToken.ThrowIfCancellationRequested(); // still before COMMIT
        tx.Commit();
        return receipt;
    }

    internal static IReadOnlyList<string> ValidateInput(string sourceFile, IReadOnlyList<ExcelImportBlock> blocks,
        CancellationToken cancellationToken)
    {
        if (blocks is null || blocks.Count == 0) throw new ArgumentException("Нет выбранных блоков Excel.");
        if (blocks.Sum(b => b.PositionCount) > 100_000)
            throw new ArgumentException("Слишком много позиций в одном импорте.");
        foreach (var b in blocks) SqlServerExcelPositionBatch.ValidateBlock(b, cancellationToken);
        // A sheet may contain several estimates; retain the established row-span key.
        var keys = blocks.Select(b => Fingerprint(sourceFile, b)).ToArray();
        if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Length)
            throw new InvalidOperationException("Одни и те же строки Excel выбраны дважды.");
        cancellationToken.ThrowIfCancellationRequested();
        return Array.AsReadOnly(keys);
    }

    // The same DML can be called by the existing revision wrapper or a future
    // admitted scoped adapter. No legacy revision, journal or COMMIT here.
    internal static void ApplyInTransaction(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<ExcelImportBlock> blocks, IReadOnlyList<string> keys, CancellationToken cancellationToken,
        bool scopedUndoKeys = false)
    {
        if (!ReferenceEquals(tx.Connection, conn) || blocks.Count != keys.Count || blocks.Count == 0)
            throw new InvalidOperationException("Exact append payload and active caller transaction required.");
        cancellationToken.ThrowIfCancellationRequested();
        SqlServerWorkspace.RequireKpActive(conn, tx, contractId);
        long objectId;
        using (var document = new SqlCommand(
            @"SELECT c.object_id,c.locked,o.archived FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)
              JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id WHERE c.id=@contract AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            document.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var reader = document.ExecuteReader();
            if (!reader.Read()) throw new ArgumentException("Документ отсутствует.");
            objectId = SqlInteger.ReadInt64(reader, 0);
            if (SqlFlag.Read(reader, 1))
                throw new InvalidOperationException("Подписанное КП заблокировано для импорта.");
            if (SqlFlag.Read(reader, 2))
                throw new InvalidOperationException("Нельзя импортировать в архивный объект.");
        }
        using (var already = new SqlCommand(
            @"SELECT l.details FROM dbo.change_log l WITH (UPDLOCK,HOLDLOCK)
              WHERE l.contract_id=@contract AND l.entity=N'contract' AND l.action=N'excel_append'
                " + (scopedUndoKeys ? """
                AND NOT EXISTS(SELECT 1 FROM dbo.change_log u WITH (UPDLOCK,HOLDLOCK)
                    WHERE u.entity=N'excel_append' AND u.action=N'undo_key'
                      AND u.entity_id=l.id AND u.contract_id=l.contract_id AND u.object_id=l.object_id)
                """ : ""), conn, tx))
        {
            already.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            var signatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var reader = already.ExecuteReader())
                while (reader.Read()) signatures.Add(reader.IsDBNull(0) ? "" : reader.GetString(0));
            if (keys.Any(signatures.Contains))
                throw new InvalidOperationException("Этот Excel-блок уже был добавлен в данное КП.");
        }

        SqlServerExcelPositionBatch.CreateStaging(conn, tx);
        using var table = SqlServerExcelPositionBatch.NewTable();
        var addedRoots = 0;
        var order = 0;
        using (var orderQuery = new SqlCommand(
            "SELECT COALESCE(MAX([order]),-1)+1 FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE contract_id=@id", conn, tx))
        {
            orderQuery.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            order = SqlInteger.RequireInt32(orderQuery.ExecuteScalar());
        }
        // New Excel sections always have new ids; existing sections and
        // contract-level financial settings are never overwritten.
        foreach (var b in blocks)
            addedRoots = checked(addedRoots + SqlServerExcelPositionBatch.AddSections(
                conn, tx, table, contractId, b, ref order, importSmr: false, cancellationToken));
        SqlServerExcelPositionBatch.Write(conn, tx, table, addedRoots, cancellationToken);
        using (var staging = new SqlCommand(
            "CREATE TABLE #excel_append_logs(id bigint NOT NULL PRIMARY KEY,details nvarchar(max) NOT NULL)", conn, tx))
            staging.ExecuteNonQuery();
        for (var i = 0; i < keys.Count; i++)
        {
            using var log = new SqlCommand(
                @"INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                  OUTPUT INSERTED.id,@details INTO #excel_append_logs(id,details)
                  VALUES (SYSDATETIME(),@user,N'contract',@contract,N'excel_append',@details,@contract,@obj)", conn, tx);
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value =
                Environment.UserName[..Math.Min(64, Environment.UserName.Length)];
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            log.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = keys[i];
            if (SqlDmlCount.Execute(log) != 1)
                throw new DBConcurrencyException("Не записано подтверждение добавления Excel.");
        }
        VerifyNewAudit(conn, tx, contractId, objectId, keys.Count);
        SqlServerExcelPositionBatch.Verify(conn, tx, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    // OUTPUT identifies the exact audit row; verify its after-image as well.
    // Called again after the scoped operation marker is written.
    internal static void VerifyNewAudit(SqlConnection conn, SqlTransaction tx, long contractId,
        long objectId, int count)
    {
        using var cmd = new SqlCommand("""
            IF (SELECT COUNT_BIG(*) FROM #excel_append_logs)<>@count OR EXISTS(
                SELECT 1 FROM #excel_append_logs expected
                LEFT JOIN dbo.change_log actual ON actual.id=expected.id
                WHERE actual.id IS NULL OR actual.contract_id IS NULL OR actual.contract_id<>@contract
                  OR actual.object_id IS NULL OR actual.object_id<>@object
                  OR actual.entity_id IS NULL OR actual.entity_id<>@contract
                  OR actual.entity COLLATE Latin1_General_100_BIN2<>N'contract'
                  OR actual.action COLLATE Latin1_General_100_BIN2<>N'excel_append'
                  OR DATALENGTH(actual.entity)<>DATALENGTH(N'contract')
                  OR DATALENGTH(actual.action)<>DATALENGTH(N'excel_append')
                  OR DATALENGTH(actual.details)<>DATALENGTH(expected.details)
                  OR CONVERT(varbinary(max),actual.details)<>CONVERT(varbinary(max),expected.details)
                  OR EXISTS(SELECT 1 FROM dbo.change_log u WHERE u.entity=N'excel_append'
                      AND u.action=N'undo_key' AND u.entity_id=actual.id
                      AND u.contract_id=@contract AND u.object_id=@object)
            ) THROW 51007,'Excel append audit row differs from submitted key',1;
            """, conn, tx);
        cmd.Parameters.Add("@count", SqlDbType.Int).Value = count;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        cmd.ExecuteNonQuery();
    }

    private static string Fingerprint(string path, ExcelImportBlock b) =>
        "ExcelAppend|" + Path.GetFileName(path).Replace("|", "_").ToLowerInvariant() +
        "|" + b.Sheet.Replace("|", "_").ToLowerInvariant() +
        "|" + b.FirstRow.ToString(CultureInfo.InvariantCulture) +
        "-" + b.LastRow.ToString(CultureInfo.InvariantCulture);
}
