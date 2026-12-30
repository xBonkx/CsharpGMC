using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    public sealed record ContractDeleteInfo(string Title, string ObjectName, int Acts, int Movements,
        IReadOnlyList<string> Details)
    {
        internal long ObjectId { get; init; }
        public IReadOnlyList<string> DiscardLosses { get; init; } = Array.Empty<string>();
        public string? DiscardToken { get; init; }
    }

    public sealed record ObjectDeleteInfo(string Name, IReadOnlyList<string> Details);

    /// <summary>Что удаляется вместе с документом — текст подтверждений (kp_editor.delete_contract).</summary>
    public static ContractDeleteInfo DescribeContractForDelete(SqlConnection conn, SqlTransaction? tx, long id)
    {
        string title, objectName;
        long objectId;
        using (var cmd = new SqlCommand(
            "SELECT c.kind,c.number,c.[date],c.name,o.name,c.object_id FROM dbo.contracts c " +
            "JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Документ не найден.");
            string Text(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            title = Documents.ContractTitleText(Text(0), Text(1), Text(2), Text(3));
            objectName = Text(4);
            objectId = SqlInteger.ReadInt64(r, 5);
        }
        int acts;
        using (var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.acts WHERE contract_id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            acts = checked((int)SqlInteger.RequireInt64(cmd.ExecuteScalar()));
        }
        int movements;
        using (var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.movements m JOIN dbo.positions p ON p.id=m.position_id " +
            "JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            movements = checked((int)SqlInteger.RequireInt64(cmd.ExecuteScalar()));
        }
        var details = WorkspaceDeletePresentation.ContractDetails(acts, movements);
        return new ContractDeleteInfo(title, objectName, acts, movements, details) { ObjectId = objectId };
    }

    /// <summary>Что удаляется вместе с объектом — текст первого подтверждения (main_window.delete_object).</summary>
    public static ObjectDeleteInfo DescribeObjectForDelete(SqlConnection conn, SqlTransaction? tx, long id)
    {
        string name;
        using (var cmd = new SqlCommand("SELECT name FROM dbo.objects WHERE id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            var value = cmd.ExecuteScalar();
            if (value is null or DBNull) throw new ArgumentException("Объект не найден.");
            name = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
        var details = new List<string>();
        var titles = new List<string>();
        using (var cmd = new SqlCommand(
            "SELECT kind,number,[date],name FROM dbo.contracts WHERE object_id=@id ORDER BY [order],id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var r = cmd.ExecuteReader();
            while (r.Read())
                titles.Add(Documents.ContractTitleText(
                    r.IsDBNull(0) ? "kp" : r.GetString(0),
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    r.IsDBNull(2) ? "" : r.GetString(2),
                    r.IsDBNull(3) ? "" : r.GetString(3)));
        }
        if (WorkspaceDeletePresentation.DocumentDetails(titles) is { } documentDetails)
            details.Add(documentDetails);
        using (var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*), COALESCE(SUM(CASE WHEN signed=1 THEN 1 ELSE 0 END), 0) FROM dbo.acts " +
            "WHERE contract_id IN (SELECT id FROM dbo.contracts WHERE object_id=@id)", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var r = cmd.ExecuteReader();
            // SUM по int возвращает int: читаем через Convert, не GetInt64.
            if (r.Read() && Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture) > 0)
            {
                var acts = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                var signed = Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture);
                details.Add(WorkspaceDeletePresentation.ActDetails(acts, signed));
            }
        }
        using (var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.shipments WHERE object_id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            var count = SqlInteger.RequireInt64(cmd.ExecuteScalar());
            if (count > 0) details.Add("ведомости выдачи: " + count);
        }
        using (var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.movements WHERE position_id IN (" +
            "SELECT id FROM dbo.positions WHERE system_id IN (" +
            "SELECT id FROM dbo.systems WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)))", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            var count = SqlInteger.RequireInt64(cmd.ExecuteScalar());
            if (count > 0) details.Add($"история закупок и выдачи: {count} записей");
        }
        return new(name, details);
    }


    public sealed record ObjectDeletePreview(ObjectDeleteInfo Info, IReadOnlyList<long> DocumentIds)
    {
        internal string? ReviewedSnapshot { get; init; }
    }

    // Read-only preflight uses exactly the same snapshot policy as the writer.
    // The short transaction is disposed without any INSERT/UPDATE/DELETE.
    public static ObjectDeletePreview PrepareObjectDelete(string connection, long id, string revision)
    {
        RequirePilotDatabase(connection);
        using var conn = SqlServerDatabase.Open(connection);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, revision);
        var rows = SqlServerTrash.ValidateObjectDeletion(conn, tx, id, out var reviewedSnapshot);
        var info = DescribeObjectForDelete(conn, tx, id);
        return new(info with { Details = info.Details.Concat(rows).ToArray() },
            ReadDeletionDocumentIds(conn, tx, id)) { ReviewedSnapshot = reviewedSnapshot };
    }

    public static ContractDeleteInfo PrepareContractDelete(string connection, long id, long objectId, string revision)
    {
        RequirePilotDatabase(connection);
        using var conn = SqlServerDatabase.Open(connection);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, revision);
        var rows = SqlServerTrash.ValidateContractDeletion(conn, tx, id, objectId);
        var info = DescribeContractForDelete(conn, tx, id);
        return info with { Details = info.Details.Concat(rows).ToArray() };
    }

    public static ContractDeleteInfo PrepareContractDeleteWithDiscard(string connection, long id, long objectId, string revision)
    {
        RequirePilotDatabase(connection);
        using var conn = SqlServerDatabase.Open(connection);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, revision);
        SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved(conn, tx, id);
        var preview = SqlServerTrash.PreviewContractDiscard(conn, tx, id, objectId);
        var info = DescribeContractForDelete(conn, tx, id);
        return info with { Details = info.Details.Concat(preview.Details).ToArray(),
            DiscardLosses = preview.Losses, DiscardToken = preview.Token };
    }

    internal static long[] ReadDeletionDocumentIds(SqlConnection conn, SqlTransaction tx, long objectId)
    {
        using var cmd = new SqlCommand("SELECT id FROM dbo.contracts WHERE object_id=@id ORDER BY id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        using var reader = cmd.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read()) ids.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
        return ids.ToArray();
    }

    private static (string Contracts, string Systems, string Positions) DeletionScopeMembership(bool wholeObject)
    {
        var contracts = wholeObject ? "SELECT id FROM dbo.contracts WHERE object_id=@id" : "SELECT id FROM dbo.contracts WHERE id=@id";
        var systems = $"SELECT id FROM dbo.systems WHERE contract_id IN ({contracts})";
        var positions = $"SELECT id FROM dbo.positions WHERE system_id IN ({systems})";
        return (contracts, systems, positions);
    }

    private static string ForeignPositionsScopePrefix(string positions) =>
        $"SELECT 1 FROM dbo.positions WHERE id NOT IN ({positions}) AND ";

    private static string ForeignPositionsCombinedScope(string positions) =>
        ForeignPositionsScopePrefix(positions) + $"(parent_id IN ({positions}) OR stage_src IN ({positions}))";

    // The entire ordinary-populated packet uses the exact same root and
    // incoming relation predicates as the established six-command route.
    internal static (string Root, string[] Checks) DeletionScopeStatements(bool wholeObject)
    {
        var root = wholeObject
            ? "SELECT COUNT_BIG(*) FROM dbo.objects WHERE id=@id AND archived=0"
            : "SELECT COUNT_BIG(*) FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id " +
              "WHERE c.id=@id AND o.archived=0 AND c.locked=0 AND c.stage_of IS NULL AND ISNULL(c.stage_rest,0)=0 " +
              "AND (@object IS NULL OR c.object_id=@object)";

        // These inbound references are not part of a standalone trash snapshot.
        // Reject them even if a future SQL FK uses SET NULL or CASCADE.
        var (contracts, systems, positions) = DeletionScopeMembership(wholeObject);
        var checks = new[]
        {
            $"SELECT 1 FROM dbo.contracts WHERE id NOT IN ({contracts}) AND stage_of IN ({contracts})",
            $"SELECT 1 FROM dbo.contracts linked JOIN dbo.contracts source ON source.id=linked.base_contract_id " +
                $"WHERE source.id IN ({contracts}) AND linked.id NOT IN ({contracts}) AND NOT ({SqlServerTrash.SafeKpSourceLinkPredicate})",
            $"SELECT 1 FROM dbo.systems WHERE id NOT IN ({systems}) AND (parent_id IN ({systems}) OR stage_sys_src IN ({systems}))",
            ForeignPositionsCombinedScope(positions),
            $"SELECT 1 FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id WHERE a.contract_id NOT IN ({contracts}) AND al.position_id IN ({positions})"
        };
        return (root, checks);
    }

    internal static string OrdinaryPopulatedDeletionScopeBatchSql()
    {
        var (root, checks) = DeletionScopeStatements(wholeObject: false);
        var (_, _, positions) = DeletionScopeMembership(wholeObject: false);
        // Distribute EXISTS over the two nullable relation predicates at the
        // SAME ordered slot. Each branch retains the identical outer NOT IN
        // and original positions membership query. SQL can seek parent_id
        // and stage_src independently instead of scanning the clustered PK.
        // One IF condition: no extra inter-statement visibility gap.
        var combined = ForeignPositionsCombinedScope(positions);
        var prefix = ForeignPositionsScopePrefix(positions);
        var split = $"EXISTS({prefix}parent_id IN ({positions})) OR EXISTS({prefix}stage_src IN ({positions}))";
        // Refuse to silently replace a different or duplicated future guard.
        if (checks.Length != 5 || checks[3] != combined || checks.Count(check => check == combined) != 1)
            throw new InvalidDataException("Invalid ordinary populated foreign positions scope order.");
        // Same early-stop and typed code, no native rows or temp objects.
        return "DECLARE @scope_result int=0;\nIF (" + root + ")<>1 BEGIN SET @scope_result=1; END\n" +
            string.Concat(checks.Select(check => check == combined
                ? "ELSE IF (" + split + ") BEGIN SET @scope_result=2; END\n"
                : "ELSE IF EXISTS(" + check + ") BEGIN SET @scope_result=2; END\n")) +
            "SELECT @scope_result;";
    }

    internal static void RequireDeletionScope(SqlConnection conn, SqlTransaction tx, long id,
        bool wholeObject, long? expectedObjectId = null, bool typedDependency = false, bool batchOrdinaryPopulated = false)
    {
        InvalidOperationException Dependency(string message) => typedDependency ?
            new SqlWriteDependencyException(message) : new InvalidOperationException(message);
        const string rootError = "Карточка архивная, документ заблокирован, является этапом или не принадлежит выбранной карточке.";
        const string linkError = "Есть ссылки из других документов. Удаление без потери связей невозможно.";
        if (batchOrdinaryPopulated)
        {
            // Same admitted transaction and exact owner. Other calls retain
            // the existing per-predicate queries and exception timing.
            if (wholeObject || id<=0 || expectedObjectId is not > 0 || !typedDependency ||
                !ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))
                throw new SqlWriteDependencyException("Ordinary populated deletion scope requires the admitted owner and transaction.");
            using var batch = new SqlCommand(OrdinaryPopulatedDeletionScopeBatchSql(), conn, tx);
            batch.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            batch.Parameters.Add("@object", SqlDbType.BigInt).Value = expectedObjectId.Value;
            // Exactly one result from the closed batch, not a row with
            // missing/unexpected status. Keep the provider's default timeout.
            using var reader = batch.ExecuteReader();
            if (reader.FieldCount != 1 || !reader.Read())
                throw new InvalidDataException("Invalid ordinary populated deletion scope result.");
            var status = SqlInteger.ReadInt64(reader, 0);
            if (reader.Read() || reader.NextResult())
                throw new InvalidDataException("Invalid ordinary populated deletion scope result.");
            switch (status)
            {
                case 0: return;
                case 1: throw Dependency(rootError);
                case 2: throw Dependency(linkError);
                default: throw new InvalidDataException("Invalid ordinary populated deletion scope result.");
            }
        }
        var (root, checks) = DeletionScopeStatements(wholeObject);
        using (var cmd = new SqlCommand(root, conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (!wholeObject) cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = (object?)expectedObjectId ?? DBNull.Value;
            if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 1)
                throw Dependency(rootError);
        }

        foreach (var check in checks)
        {
            using var cmd = new SqlCommand("SELECT CASE WHEN EXISTS(" + check + ") THEN 1 ELSE 0 END", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (checked((int)SqlInteger.RequireInt64(cmd.ExecuteScalar())) != 0)
                throw Dependency(linkError);
        }
    }

    private static void CaptureContractDeletionKeys(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        // Keep only the PKs covered by the existing cascade, before trash or audit
        // triggers can change their parents. Store the set inside this transaction.
        // Create in a parameterless session batch, not inside the parameterized
        // sp_executesql scope of Execute; later commands must see the table.
        using (var create = new SqlCommand("""
            CREATE TABLE #contract_delete_keys (kind tinyint NOT NULL, id bigint NOT NULL,
                link_object_id bigint NULL, link_kind nvarchar(16) NULL, PRIMARY KEY (kind,id));
            SELECT TOP (0) id+CONVERT(bigint,0) AS id,item_id,
                CONVERT(binary(8),price) AS price_bits,CONVERT(binary(8),purchase_price) AS purchase_bits,
                DATALENGTH([date]) AS date_length,CONVERT(varbinary(max),[date]) AS date_bytes,created_at
            INTO #contract_delete_price_history FROM dbo.price_history;
            CREATE UNIQUE CLUSTERED INDEX ix_contract_delete_price_history ON #contract_delete_price_history(id);
            """, conn, tx))
            create.ExecuteNonQuery();

        Execute(conn, tx, """
            -- Legacy detaches these rows; preserve their original payload even
            -- if the trash or audit trigger runs before the UPDATE.
            INSERT #contract_delete_price_history
              SELECT id,item_id,CONVERT(binary(8),price),CONVERT(binary(8),purchase_price),
                     DATALENGTH([date]),CONVERT(varbinary(max),[date]),created_at
              FROM dbo.price_history WHERE contract_id=@id;

            INSERT #contract_delete_keys (kind,id)
              SELECT 1,id FROM dbo.systems WHERE contract_id=@id
              UNION ALL SELECT 3,id FROM dbo.acts WHERE contract_id=@id
              UNION ALL SELECT 8,id FROM dbo.smr_costs WHERE contract_id=@id
              UNION ALL SELECT 9,id FROM dbo.attachments WHERE contract_id=@id
              UNION ALL SELECT 10,id FROM dbo.spec_revisions WHERE contract_id=@id;

            INSERT #contract_delete_keys (kind,id)
              SELECT 2,p.id FROM #contract_delete_keys k JOIN dbo.positions p ON p.system_id=k.id WHERE k.kind=1;

            INSERT #contract_delete_keys (kind,id)
              SELECT 4,al.id FROM #contract_delete_keys k JOIN dbo.act_lines al ON al.act_id=k.id WHERE k.kind=3
              UNION ALL SELECT 5,sl.id FROM #contract_delete_keys k JOIN dbo.shipment_lines sl ON sl.position_id=k.id WHERE k.kind=2
              UNION ALL SELECT 6,q.id FROM #contract_delete_keys k JOIN dbo.procurement q ON q.position_id=k.id WHERE k.kind=2
              UNION ALL SELECT 7,m.id FROM #contract_delete_keys k JOIN dbo.movements m ON m.position_id=k.id WHERE k.kind=2;
            """, contractId);
    }

    private static void VerifyContractDeletion(SqlConnection conn, SqlTransaction tx, long contractId,
        long trashId, string trashPayload, ContractDeleteInfo original)
    {
        // Check the former keys without using their *current* parents: a
        // relocated row or a trigger recreation under the same ID is not a deletion.
        using var proof = new SqlCommand("""
            SELECT t.id,t.kind,t.title,t.object_name,
                CASE WHEN DATALENGTH(t.data)=DATALENGTH(@payload)
                   AND CONVERT(varbinary(max),t.data)=CONVERT(varbinary(max),@payload)
                  THEN CONVERT(bit,1) ELSE CONVERT(bit,0) END,
                CASE WHEN EXISTS(SELECT 1 FROM dbo.objects o WHERE o.id=@object AND o.archived=0)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.stage_of=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.base_contract_id=@id)
                  AND NOT EXISTS(
                    SELECT 1 FROM #contract_delete_keys k WHERE k.kind=11 AND NOT EXISTS(
                      SELECT 1 FROM dbo.contracts link
                      WHERE link.id=k.id AND link.object_id=k.link_object_id
                        AND DATALENGTH(link.kind)=DATALENGTH(k.link_kind)
                        AND CONVERT(varbinary(32),link.kind)=CONVERT(varbinary(32),k.link_kind)
                        AND link.base_contract_id IS NULL AND link.stage_of IS NULL
                        AND ISNULL(link.stage_rest,0)=0 AND ISNULL(link.locked,0)=0
                        AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=link.id)))
                  AND NOT EXISTS(SELECT 1 FROM dbo.systems WHERE contract_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.smr_costs WHERE contract_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.attachments WHERE contract_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.spec_revisions WHERE contract_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.price_history WHERE contract_id=@id)
                  AND NOT EXISTS(
                    SELECT id,item_id,price_bits,purchase_bits,date_length,date_bytes,created_at
                    FROM #contract_delete_price_history
                    EXCEPT
                    SELECT h.id,h.item_id,CONVERT(binary(8),h.price),CONVERT(binary(8),h.purchase_price),
                           DATALENGTH(h.[date]),CONVERT(varbinary(max),h.[date]),h.created_at
                    FROM #contract_delete_price_history k JOIN dbo.price_history h ON h.id=k.id
                    WHERE h.contract_id IS NULL)
                  AND NOT EXISTS(
                    SELECT 1 FROM #contract_delete_keys k JOIN dbo.systems r ON r.id=k.id WHERE k.kind=1
                    UNION ALL SELECT 1 FROM #contract_delete_keys k JOIN dbo.positions r ON r.id=k.id WHERE k.kind=2
                    UNION ALL SELECT 1 FROM #contract_delete_keys k JOIN dbo.acts r ON r.id=k.id WHERE k.kind=3
                    UNION ALL SELECT 1 FROM #contract_delete_keys k JOIN dbo.act_lines r ON r.id=k.id WHERE k.kind=4
                    UNION ALL SELECT 1 FROM #contract_delete_keys k JOIN dbo.shipment_lines r ON r.id=k.id WHERE k.kind=5
                    UNION ALL SELECT 1 FROM #contract_delete_keys k JOIN dbo.procurement r ON r.id=k.id WHERE k.kind=6
                    UNION ALL SELECT 1 FROM #contract_delete_keys k JOIN dbo.movements r ON r.id=k.id WHERE k.kind=7
                    UNION ALL SELECT 1 FROM #contract_delete_keys k JOIN dbo.smr_costs r ON r.id=k.id WHERE k.kind=8
                    UNION ALL SELECT 1 FROM #contract_delete_keys k JOIN dbo.attachments r ON r.id=k.id WHERE k.kind=9
                    UNION ALL SELECT 1 FROM #contract_delete_keys k JOIN dbo.spec_revisions r ON r.id=k.id WHERE k.kind=10)
                  THEN CONVERT(bit,1) ELSE CONVERT(bit,0) END
            FROM dbo.trash t WHERE t.id=@trash;
            """, conn, tx);
        proof.Parameters.Add("@trash", SqlDbType.BigInt).Value = trashId;
        proof.Parameters.Add("@payload", SqlDbType.NVarChar, -1).Value = trashPayload;
        proof.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        proof.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
        using var reader = proof.ExecuteReader();
        RequireContractDeletionProof(reader, trashId, original.Title, original.ObjectName);
    }

    internal static void RequireContractDeletionProof(DbDataReader row, long trashId, string title, string objectName)
    {
        string? Text(int i) => row.IsDBNull(i) ? null : row.GetString(i);
        if (row.FieldCount != 6 || !row.Read() || trashId <= 0 ||
            SqlInteger.ReadInt64(row,0) != trashId || Text(1) != "contract" ||
            Text(2) != title || Text(3) != objectName || row.IsDBNull(4) ||
            !SqlFlag.Read(row,4) || !SqlFlag.Read(row,5) ||
            row.Read() || row.NextResult())
            throw new DBConcurrencyException("Удаление документа или его запись в корзине не подтверждены.");
    }

    private static void RequireSingleDeletion(SqlConnection conn, SqlTransaction tx, string table, long id, bool requireNativeCount=false)
    {
        var sql = table switch
        {
            "objects" => "DELETE dbo.[objects] WHERE id=@id",
            // Detachment already ran. Refuse any late reference before a
            // schema with SET NULL could silently detach an uncaptured row.
            "contracts" => """
                DELETE c FROM dbo.contracts c WHERE c.id=@id
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id AND d.id<>c.id)
                """,
            _ => throw new ArgumentException(nameof(table))
        };
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        if ((requireNativeCount || table == "contracts" ? SqlDmlCount.Execute(cmd) : cmd.ExecuteNonQuery()) != 1)
            throw new DBConcurrencyException("Удаляемая запись изменилась.");
    }

    private static void CommitDeletion(SqlTransaction tx)
    {
        try { tx.Commit(); }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or TimeoutException)
        {
            throw new TrashCommitUnknownException(ex);
        }
    }
}
