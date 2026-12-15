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
        if (blocks.Sum(b => b.PositionCount) > 100_000)
            throw new ArgumentException("Слишком много позиций в одном импорте.");
        foreach (var b in blocks) SqlServerExcelPositionBatch.ValidateBlock(b, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var revision = SqlServerDatabase.LockRevision(conn, tx);
        if (revision is null)
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        var before = SqlServerDatabase.RequireDocumentBaseline(conn, tx, (int)contractId,
            expectedRevision, revision, documentBaseline);
        SqlServerWorkspace.RequireKpActive(conn, tx, contractId);
        long objectId;
        using (var document = new SqlCommand(
            @"SELECT c.object_id,c.locked,o.archived FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)
              JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id WHERE c.id=@contract AND ISNULL(c.stage_rest,0)=0", conn, tx))
        {
            document.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var reader = document.ExecuteReader();
            if (!reader.Read()) throw new ArgumentException("Документ отсутствует.");
            objectId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Подписанное КП заблокировано для импорта.");
            if (Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Нельзя импортировать в архивный объект.");
        }
        // A source sheet may contain several estimates: provenance includes the Excel row span.
        var keys = blocks.Select(b => Fingerprint(sourceFile, b)).ToList();
        if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Count)
            throw new InvalidOperationException("Одни и те же строки Excel выбраны дважды.");
        using (var already = new SqlCommand(
            @"SELECT details FROM dbo.change_log WITH (UPDLOCK,HOLDLOCK)
              WHERE contract_id=@contract AND entity=N'contract' AND action=N'excel_append'", conn, tx))
        {
            already.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            var signatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var reader = already.ExecuteReader())
                while (reader.Read()) signatures.Add(reader.IsDBNull(0) ? "" : reader.GetString(0));
            if (keys.Any(signatures.Contains))
                throw new InvalidOperationException("Этот Excel-блок уже был добавлен в данное КП.");
        }

        using var table = SqlServerExcelPositionBatch.NewTable();
        var addedRoots = 0;
        var order = 0;
        using (var orderQuery = new SqlCommand(
            "SELECT COALESCE(MAX([order]),-1)+1 FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE contract_id=@id", conn, tx))
        {
            orderQuery.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            order = SqlInteger.RequireInt32(orderQuery.ExecuteScalar());
        }
        foreach (var b in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // New Excel sections always have new ids; existing sections are never altered.
            var mapped = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var section in b.Sections)
            {
                var parentId = mapped.TryGetValue(section.Parent, out var mappedParent)
                    ? (long?)mappedParent : null;
                using var addSection = new SqlCommand(
                    @"INSERT dbo.systems(contract_id,parent_id,name,[order],smr_amount,heading,source_num,stage_sys_src)
                      OUTPUT INSERTED.id VALUES(@contract,@parent,@name,@order,@smr,@heading,@source,NULL)", conn, tx);
                addSection.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
                addSection.Parameters.Add("@parent", SqlDbType.BigInt).Value = parentId is long parent ? parent : DBNull.Value;
                addSection.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = section.Name;
                addSection.Parameters.Add("@order", SqlDbType.Int).Value = order++;
                // Do not silently add financial SMR to an existing contract: sections
                // are appended, while contract-level totals/settings remain unchanged.
                addSection.Parameters.Add("@smr", SqlDbType.Float).Value = DBNull.Value;
                addSection.Parameters.Add("@heading", SqlDbType.NVarChar, 255).Value = section.Heading;
                addSection.Parameters.Add("@source", SqlDbType.NVarChar, 32).Value = section.SourceNumber;
                var sectionId = SqlInteger.RequireInt64(addSection.ExecuteScalar());
                if (section.Positions.Count == 0) mapped[section.Name] = sectionId;
                addedRoots = checked(addedRoots + SqlServerExcelPositionBatch.AddSectionRows(table, sectionId, section, cancellationToken));
            }
        }
        SqlServerExcelPositionBatch.Write(conn, tx, table, addedRoots, cancellationToken);
        for (var i = 0; i < keys.Count; i++)
        {
            using var log = new SqlCommand(
                @"INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                  VALUES (SYSDATETIME(),@user,N'contract',@contract,N'excel_append',@details,@contract,@obj)", conn, tx);
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value =
                Environment.UserName[..Math.Min(64, Environment.UserName.Length)];
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            log.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = keys[i];
            log.ExecuteNonQuery();
        }
        SqlServerExcelPositionBatch.Verify(conn, tx, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, (int)contractId,
            expectedRevision, revision, updated, before);
        cancellationToken.ThrowIfCancellationRequested(); // still before COMMIT
        tx.Commit();
        return receipt;
    }

    private static string Fingerprint(string path, ExcelImportBlock b) =>
        "ExcelAppend|" + Path.GetFileName(path).Replace("|", "_").ToLowerInvariant() +
        "|" + b.Sheet.Replace("|", "_").ToLowerInvariant() +
        "|" + b.FirstRow.ToString(CultureInfo.InvariantCulture) +
        "-" + b.LastRow.ToString(CultureInfo.InvariantCulture);
}
