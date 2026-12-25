using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    internal const int MaxExcelPreservedRows = 512;
    internal bool IsExcelQuantityBatch => excelQuantity is not null;

    // Existing owned financial adapter and protected receipt format; no
    // additional runtime kind or permission. No UI/SQL work takes place here.
    internal static SqlEstimateIdentityCommand CreateExcelQuantityBatch(ScopedExcelQuantityBatchEvidence evidence,
        Guid operation, Guid session,bool inverse=false)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if(evidence.ReviewedNativeFamily.Count!=0 && evidence.ReviewedFamilyDigest is null)
            throw new SqlWriteDependencyException("Reviewed Excel family must be sealed by the native comparison Snapshot.");
        var selected = evidence.Edits.Select(edit => edit.Existing.Id).ToArray();
        if(evidence.ReviewedNativeFamily.Any(row=>selected.Contains(row.Id)))
            throw new SqlWriteDependencyException("Reviewed Excel family is read-only.");
        var original = new SqlEstimateIdentityOriginal(evidence.Nonce, evidence.Owner, evidence.Edits.Select(edit => edit.NativeOriginal));
        var after = evidence.Edits.ToDictionary(edit => edit.Existing.Id,
            edit => edit.NativeOriginal with { Quantity = edit.NextQuantity, Extra = edit.NextProvenance });
        return new(original, "qty", selected, inverse ? after : original.Rows, inverse ? original.Rows : after,
            null, operation, session, excelQuantity: evidence);
    }

    // Capture once from the same authoritative comparison Snapshot; the base
    // quantity preflight below does not reread the freshly sealed family.
    internal static ScopedExcelQuantityBatchEvidence PrepareExcelQuantityPreview(SqlConnection conn,SqlTransaction tx,
        ScopedExcelQuantityBatchEvidence evidence,SqlServerExcelExistingUpdate.ComparisonSnapshot comparison,CancellationToken token)
    {
        if(comparison.Require(conn,tx,evidence.Nonce,evidence.Owner.ContractId)!=evidence.Owner || !comparison.WithinQuantityLimit)
            throw new SqlWriteDependencyException("Reviewed Excel comparison changed.");
        var captured=evidence.CaptureReviewedFamily(conn,tx,token);
        CreateExcelQuantityBatch(captured,Guid.NewGuid(),Guid.NewGuid()).RequireExcelQuantitySnapshotCore(conn,tx,token,comparison);
        return captured;
    }

    internal void RequireExcelQuantitySnapshot(SqlConnection conn, SqlTransaction tx, CancellationToken token,
        SqlServerExcelExistingUpdate.ComparisonSnapshot? comparison = null)
    {
        RequireExcelQuantitySnapshotCore(conn,tx,token,comparison);
        RequireReviewedExcelFamily(conn,tx,token);
    }

    private void RequireExcelQuantitySnapshotCore(SqlConnection conn,SqlTransaction tx,CancellationToken token,
        SqlServerExcelExistingUpdate.ComparisonSnapshot? comparison)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (excelQuantity is null || previous is not null)
            throw new InvalidOperationException("Для проверки Excel требуется новый подготовленный пакет.");
        RequireExcelIndexedRanges(conn, tx, token);
        if (comparison is null) RequireExcelPreservedLimit(conn, tx, token);
        else if (comparison.Require(conn,tx,original.Nonce,original.Owner.ContractId)!=original.Owner || !comparison.WithinQuantityLimit)
            throw new SqlWriteDependencyException("Не подтверждён размер исходного снимка КП.");
        RequireCurrent(conn, tx, before, selected.ToDictionary(id => id, id => (long?)before[id].Catalog.Value), token);
        RequireExcelQuantityTargets(conn, tx, token);
    }

    // A specification append can compose this exact pair mutation inside its
    // own transaction. The parent adapter owns the one typed journal and the
    // complete preserved graph including generated IDs; do not record here.
    internal void RequireCombinedQuantityAdmission(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        using var cmd=new SqlCommand("SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.gmc_write_adapters "+
            (tx.IsolationLevel==IsolationLevel.ReadCommitted ? "WITH(HOLDLOCK) " : "")+
            "WHERE protocol_version=2 AND enabled=1 AND DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)) THEN 1 ELSE 0 END);",conn,tx);
        cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=Kind;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        if(SqlReadCancellation.Scalar(cmd,token) is not true)throw new SqlWriteDependencyException("Запись объёмов Excel недоступна.");
    }

    internal void ApplyCombinedQuantity(SqlConnection conn,SqlTransaction tx)
    {
        if(excelQuantity is null || previous is not null)throw new InvalidOperationException("Expected exact Excel quantity pairs.");
        RequireCombinedQuantityAdmission(conn,tx,default);
        RequireExcelIndexedRanges(conn,tx,default);
        RequireExcelPreservedLimit(conn,tx,default);
        RequireCurrent(conn,tx,before,selected.ToDictionary(id=>id,id=>(long?)before[id].Catalog.Value),default);
        RequireExcelQuantityTargets(conn,tx,default);
        WriteExcelQuantityPairs(conn,tx);
    }

    internal void VerifyCombinedQuantity(SqlConnection conn,SqlTransaction tx,Guid auditOperation,bool beforeState,CancellationToken token)
    {
        if(excelQuantity is null || previous is not null)throw new InvalidOperationException("Expected exact Excel quantity pairs.");
        var state=beforeState ? before : after;
        RequireCurrent(conn,tx,state,selected.ToDictionary(id=>id,id=>(long?)state[id].Catalog.Value),token);
        RequireExcelQuantityTargets(conn,tx,token);
        VerifyExcelQuantityAudit(conn,tx,token,auditOperation);
        RequireExcelPreservedLimit(conn,tx,token);
    }

    private SqlWriteReceipt ApplyExcelQuantityAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        using (var slot = new SqlCommand(SqlWriteGeneratedIds.RequireFixtureColumnSql, conn, tx)) slot.ExecuteNonQuery();
        var catalogs = selected.ToDictionary(id => id, id => (long?)before[id].Catalog.Value);
        if (previous is { } history)
        {
            var prior = ReadProof(conn, tx, history, default);
            if (prior.Count != catalogs.Count || prior.Any(row => !catalogs.TryGetValue(row.Key, out var current) ||
                    row.Value.Before != current || row.Value.After != current))
                throw new SqlWriteDependencyException("Изменился исходный журнал объёмов Excel.");
        }

        RequireExcelIndexedRanges(conn, tx, default);
        RequireExcelPreservedLimit(conn, tx, default);
        RequireCurrent(conn, tx, before, catalogs, default);
        RequireExcelQuantityTargets(conn, tx, default);
        RequireReviewedExcelFamily(conn,tx,default);
        var preserved = ReadExcelPreservedDigest(conn, tx);
        WriteExcelQuantityPairs(conn, tx);

        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = EncodeProof(catalogs.ToDictionary(p => p.Key, p => new CatalogDelta(p.Value, p.Value))) };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);

        RequireCurrent(conn, tx, after, catalogs, default);
        RequireExcelQuantityTargets(conn, tx, default);
        RequireReviewedExcelFamily(conn,tx,default);
        VerifyExcelQuantityAudit(conn, tx, default);
        RequireExcelPreservedLimit(conn, tx, default);
        if (!string.Equals(preserved, ReadExcelPreservedDigest(conn, tx), StringComparison.Ordinal))
            throw new SqlWriteDependencyException("При импорте Excel изменились посторонние данные КП.");
        var proof = ReadProof(conn, tx, new(intent), default);
        if (proof.Count != catalogs.Count || proof.Any(pair => !catalogs.TryGetValue(pair.Key, out var current) ||
                pair.Value.Before != current || pair.Value.After != current))
            throw new SqlWriteDependencyException("Журнал Excel не подтверждает сохранённые позиции.");
        return receipt;
    }

    private static void RequireExcelIndexedRanges(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        // Do not turn a missing FK access path into a table/range scan under
        // HOLDLOCK. Filtered, disabled and non-leading indexes are not proof.
        using var command = new SqlCommand("""
            SELECT TOP(1) CONCAT(w.tbl,N'.',w.col) FROM (VALUES
                (N'contracts',N'id'),(N'contracts',N'stage_of'),(N'contracts',N'base_contract_id'),
                (N'acts',N'contract_id'),(N'systems',N'id'),(N'systems',N'contract_id'),
                (N'positions',N'id'),(N'positions',N'system_id'),(N'positions',N'parent_id'),(N'positions',N'stage_src'),
                (N'act_lines',N'position_id'),(N'procurement',N'position_id'),(N'movements',N'position_id'),
                (N'shipment_lines',N'position_id'),(N'change_log',N'contract_id')
            ) w(tbl,col) WHERE NOT EXISTS(
                SELECT 1 FROM sys.indexes i
                JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                WHERE i.object_id=OBJECT_ID(N'dbo.'+w.tbl,N'U') AND i.type IN(1,2)
                  AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND i.allow_row_locks=1
                  AND k.key_ordinal=1 AND k.is_included_column=0 AND c.name=w.col AND c.is_computed=0
                  AND c.user_type_id=c.system_type_id AND c.system_type_id IN (56,127)
                  AND (w.col<>N'id' OR (i.is_unique=1 AND NOT EXISTS(
                      SELECT 1 FROM sys.index_columns rest
                      WHERE rest.object_id=i.object_id AND rest.index_id=i.index_id AND rest.key_ordinal>1))))
            ORDER BY w.tbl,w.col;
            """, conn, tx);
        using var cancellation = SqlReadCancellation.Register(command, token);
        if (SqlReadCancellation.Scalar(command, token) is string missing)
            throw new SqlWriteDependencyException($"Запись Excel недоступна: нет нужного индекса для {missing}. Сравнение доступно.");
    }

    private void RequireExcelPreservedLimit(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        var hint = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH(ROWLOCK,HOLDLOCK,FORCESEEK)" : " WITH(FORCESEEK)";
        using var command = new SqlCommand(("""
            SELECT CONVERT(bit, CASE WHEN 1 +
                (SELECT COUNT_BIG(*) FROM (SELECT TOP(@limit) s.id FROM dbo.systems s{{seek}}
                    WHERE s.contract_id=@contract) bounded_sections) +
                (SELECT COUNT_BIG(*) FROM (SELECT TOP(@limit) p.id FROM dbo.positions p{{seek}}
                    JOIN dbo.systems s{{seek}} ON s.id=p.system_id WHERE s.contract_id=@contract) bounded_positions)
                <= @limit THEN 1 ELSE 0 END);
            """).Replace("{{seek}}", hint, StringComparison.Ordinal), conn, tx);
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Owner.ContractId;
        command.Parameters.Add("@limit", SqlDbType.Int).Value = MaxExcelPreservedRows;
        using var cancellation = SqlReadCancellation.Register(command, token);
        if (SqlReadCancellation.Scalar(command, token) is not true)
            throw new SqlWriteDependencyException("КП слишком велико для безопасной проверки всего пакета Excel.");
    }

    private void RequireExcelQuantityTargets(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        // Under the executor's ReadCommitted transaction keep every matching
        // physical key/range until COMMIT. Under readback use its owned Snapshot.
        var locks = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH(ROWLOCK,HOLDLOCK,FORCESEEK)" : " WITH(FORCESEEK)";
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        var targets = BindExcelTargets(cmd);
        cmd.CommandText = ("""
            IF NOT EXISTS(SELECT 1 FROM dbo.contracts c{{hold}} WHERE c.id=@contract AND
                c.kind=N'kp' AND c.locked=0 AND c.stage_of IS NULL AND c.stage_rest=0 AND
                c.agreement_id IS NULL AND c.base_contract_id IS NULL AND DATALENGTH(c.m2_mode)=0)
              OR EXISTS(SELECT 1 FROM dbo.contracts c{{hold}} WHERE c.stage_of=@contract)
              OR EXISTS(SELECT 1 FROM dbo.contracts c{{hold}} WHERE c.base_contract_id=@contract)
              OR EXISTS(SELECT 1 FROM dbo.acts a{{hold}} WHERE a.contract_id=@contract)
              THROW 51007,'Excel quantity requires an independent ordinary KP',1;

            SELECT p.id,p.source_row,p.[num],s.name,up.name,p.price,p.purchase_price,p.work_price,p.note
            FROM dbo.positions p{{hold}} JOIN dbo.systems s{{hold}} ON s.id=p.system_id
            LEFT JOIN dbo.systems up{{hold}} ON up.id=s.parent_id
            WHERE s.contract_id=@contract AND p.id IN ({{ids}})
              AND (s.parent_id IS NULL OR up.contract_id=@contract)
              AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.area_manual IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.positions child{{hold}} WHERE child.parent_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions child{{hold}} WHERE child.stage_src=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a{{hold}} WHERE a.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.procurement q{{hold}} WHERE q.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.movements m{{hold}} WHERE m.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sh{{hold}} WHERE sh.position_id=p.id)
            ORDER BY p.id;
            """).Replace("{{hold}}", locks, StringComparison.Ordinal).Replace("{{ids}}", targets, StringComparison.Ordinal);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var budget = new SqlFeedProjectionBudget();
        var witness = new SqlNativeValueWitness(bufferedSqlText: true);
        foreach (var edit in excelQuantity!.Edits)
        {
            var row = edit.Existing;
            if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != row.Id)
                throw new SqlWriteDependencyException("Строка Excel исчезла или получила связь. Пакет отменён.");
            token.ThrowIfCancellationRequested();
            budget.Charge(reader, 2); budget.Charge(reader, 3); budget.Charge(reader, 4); budget.Charge(reader, 8);
            var parent = reader.IsDBNull(4) ? "" : reader.GetString(4);
            var path = parent.Length == 0 ? reader.GetString(3) : parent + " / " + reader.GetString(3);
            static SqlWriteValue Native(decimal? value) => SqlWriteValue.From(value is decimal money ? (double?)money : null);
            if ((reader.IsDBNull(1) ? (int?)null : checked((int)SqlInteger.ReadInt64(reader, 1))) != row.SourceRow ||
                (reader.IsDBNull(2) ? "" : reader.GetString(2)) != row.Number || path != row.SectionPath ||
                !witness.Matches(reader, 5, Native(row.Price)) || !witness.Matches(reader, 6, Native(row.PurchasePrice)) ||
                !witness.Matches(reader, 7, Native(row.WorkPrice)) ||
                (reader.IsDBNull(8) ? "" : reader.GetString(8)) != row.Note)
                throw new SqlWriteDependencyException("Цена, исходная метка или раздел позиции Excel изменились.");
        }
        if (reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Неоднозначный состав строк Excel.");
    }

    private string BindExcelTargets(SqlCommand cmd)
    {
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Owner.ContractId;
        return string.Join(",", selected.Select((id, i) =>
        {
            var name = "@id" + i;
            cmd.Parameters.Add(name, SqlDbType.BigInt).Value = id;
            return name;
        }));
    }

    // Complete physical family in the current transaction. The readonly members
    // are not selected write targets. Checking both existing and missing child/
    // procurement/link ranges prevents a newly attached protected dependency.
    internal static string ReadReviewedExcelFamilyDigest(SqlConnection conn,SqlTransaction tx,long contract,
        ExcelExistingUpdatePlan.ReviewedQuantityFamily family,CancellationToken token)
    {
        var native=family.NativeRows;
        if(family.Mapped.Count<1 || native.Count is <2 or >MaxExcelPreservedRows || native.Select(row=>row.Id).Distinct().Count()!=native.Count ||
            family.Mapped.Any(row=>!row.RetainsOrdinaryValues) || family.OmittedChildren.Any(row=>row.ParentId is null))
            throw new SqlWriteDependencyException("Incomplete reviewed Excel family.");
        var locks=tx.IsolationLevel==IsolationLevel.ReadCommitted ? " WITH(ROWLOCK,HOLDLOCK,FORCESEEK)" : "";
        using var cmd=new SqlCommand("""
            DECLARE @wanted TABLE(id bigint PRIMARY KEY, system_id bigint NOT NULL, parent_id bigint NULL);
            INSERT @wanted SELECT id,system_id,parent_id FROM OPENJSON(@family)
                WITH(id bigint '$.id',system_id bigint '$.system',parent_id bigint '$.parent');
            IF EXISTS(SELECT 1 FROM @wanted w WHERE NOT EXISTS(
                SELECT 1 FROM dbo.positions p{{hold}} JOIN dbo.systems s{{hold}} ON s.id=p.system_id
                WHERE p.id=w.id AND p.system_id=w.system_id AND s.contract_id=@contract AND
                    (p.parent_id=w.parent_id OR p.parent_id IS NULL AND w.parent_id IS NULL) AND
                    s.parent_id IS NULL AND s.stage_sys_src IS NULL AND p.stage_src IS NULL AND
                    p.area_manual IS NULL AND ISNULL(p.out_of_kp,0)=0))
              OR EXISTS(SELECT 1 FROM @wanted w JOIN dbo.positions child{{hold}} ON child.parent_id=w.id
                WHERE NOT EXISTS(SELECT 1 FROM @wanted member WHERE member.id=child.id AND member.parent_id=w.id))
              OR EXISTS(SELECT 1 FROM @wanted w JOIN dbo.positions p{{hold}} ON p.stage_src=w.id)
              OR EXISTS(SELECT 1 FROM @wanted w JOIN dbo.act_lines a{{hold}} ON a.position_id=w.id)
              OR EXISTS(SELECT 1 FROM @wanted w JOIN dbo.procurement p{{hold}} ON p.position_id=w.id)
              OR EXISTS(SELECT 1 FROM @wanted w JOIN dbo.movements m{{hold}} ON m.position_id=w.id)
              OR EXISTS(SELECT 1 FROM @wanted w JOIN dbo.shipment_lines sh{{hold}} ON sh.position_id=w.id)
              THROW 51007,'Reviewed Excel family changed or acquired a protected dependency',1;

            SELECT s.* FROM (SELECT DISTINCT system_id FROM @wanted) w
            JOIN dbo.systems s{{hold}} ON s.id=w.system_id ORDER BY s.id;
            SELECT p.* FROM @wanted w JOIN dbo.positions p{{hold}} ON p.id=w.id ORDER BY p.id;
            """.Replace("{{hold}}",locks,StringComparison.Ordinal),conn,tx);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;
        cmd.Parameters.Add("@family",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(native.Select(row=>
            new {id=row.Id,system=row.SystemId,parent=row.ParentId}));
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        return DigestExcelNativeRows(reader,2,token,expectedRows:native.Count+native.Select(row=>row.SystemId).Distinct().Count());
    }

    private void RequireReviewedExcelFamily(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(excelQuantity is not {ReviewedScope:{} family} reviewed)return;
        if(reviewed.ReviewedFamilyDigest is not {} expected ||
            !string.Equals(expected,ReadReviewedExcelFamilyDigest(conn,tx,original.Owner.ContractId,family,token),
                StringComparison.Ordinal))
            throw new SqlWriteDependencyException("Reviewed Excel family native preimage changed; compare again.");
    }

    private string ReadExcelPreservedDigest(SqlConnection conn, SqlTransaction tx)
    {
        // Whole ordinary document, excluding exactly the two owned columns
        // on selected rows. Row identity and order still enter the digest.
        using var cmd = new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WITH(ROWLOCK,HOLDLOCK,FORCESEEK) WHERE c.id=@contract;
            SELECT s.* FROM dbo.systems s WITH(ROWLOCK,HOLDLOCK,FORCESEEK) WHERE s.contract_id=@contract ORDER BY s.id;
            SELECT p.* FROM dbo.positions p WITH(ROWLOCK,HOLDLOCK,FORCESEEK)
                JOIN dbo.systems s WITH(ROWLOCK,HOLDLOCK,FORCESEEK) ON s.id=p.system_id WHERE s.contract_id=@contract ORDER BY p.id;
            """, conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Owner.ContractId;
        using var reader = cmd.ExecuteReader();
        return DigestExcelNativeRows(reader,3,default,selectedIds);
    }

    internal static string DigestExcelNativeRows(DbDataReader reader,int expectedResults,CancellationToken token,
        IReadOnlySet<long>? selected=null,int? expectedRows=null)
    {
        using var sha = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        using var binary = new BinaryWriter(stream);
        var result = 0;
        var rows = 0;
        do
        {
            binary.Write(++result);
            while (reader.Read())
            {
                if (++rows > MaxExcelPreservedRows)
                    throw new SqlWriteDependencyException("КП слишком велико для безопасной проверки всего пакета Excel.");
                binary.Write((byte)1);
                var isTarget = result == 3 && selected?.Contains(SqlInteger.ReadInt64(reader, reader.GetOrdinal("id")))==true;
                for (var ordinal = 0; ordinal < reader.FieldCount; ordinal++)
                {
                    if (isTarget && reader.GetName(ordinal) is "qty" or "extra_json") continue;
                    SqlNativeValueWitness.WriteEvidence(binary, reader, ordinal,token);
                }
            }
            binary.Write((byte)0);
        } while (reader.NextResult());
        if (result != expectedResults || rows == 0 || expectedRows is int expected && rows!=expected) throw new SqlWriteDependencyException("Неполный контрольный снимок КП.");
        binary.Flush();
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);
    }

    private void WriteExcelQuantityPairs(SqlConnection conn, SqlTransaction tx)
    {
        // A metadata-only rename owns the exact raw qty as a guard but does
        // not issue even a no-op UPDATE to that (possibly manual) column.
        WritePairs(selected.Where(id=>!before[id].Quantity.Equals(after[id].Quantity)).ToArray(),true);
        WritePairs(selected.Where(id=>before[id].Quantity.Equals(after[id].Quantity)).ToArray(),false);

        void WritePairs(long[] ids,bool quantity)
        {
            if(ids.Length==0)return;
            using var update=new SqlCommand {Connection=conn,Transaction=tx};
            update.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Owner.ContractId;
            var tuples=ids.Select((id,i)=>
            {
                update.Parameters.Add("@id"+i,SqlDbType.BigInt).Value=id;
                update.Parameters.Add("@oldQty"+i,SqlDbType.Float).Value=before[id].Quantity.Value!;
                update.Parameters.Add("@newQty"+i,SqlDbType.Float).Value=after[id].Quantity.Value!;
                update.Parameters.Add("@oldExtra"+i,SqlDbType.NVarChar,-1).Value=before[id].Extra.Value!;
                update.Parameters.Add("@newExtra"+i,SqlDbType.NVarChar,-1).Value=after[id].Extra.Value!;
                return $"(@id{i},@oldQty{i},@newQty{i},@oldExtra{i},@newExtra{i})";
            });
            update.CommandText=(quantity ? "UPDATE p SET qty=w.new_qty,extra_json=w.new_extra" :
                "UPDATE p SET extra_json=w.new_extra") + " FROM dbo.positions p WITH(ROWLOCK) " +
                "JOIN dbo.systems s ON s.id=p.system_id JOIN (VALUES "+string.Join(",",tuples)+
                ") w(id,old_qty,new_qty,old_extra,new_extra) ON w.id=p.id WHERE s.contract_id=@contract "+
                "AND CONVERT(binary(8),p.qty)=CONVERT(binary(8),w.old_qty) "+
                "AND DATALENGTH(p.extra_json)=DATALENGTH(w.old_extra) "+
                "AND CONVERT(varbinary(max),p.extra_json)=CONVERT(varbinary(max),w.old_extra)";
            if(SqlDmlCount.Execute(update)!=ids.Length)
                throw new SqlWriteDependencyException("Изменён объём или исходная метка Excel. Пакет отменён.");
        }
        using var audit = new SqlCommand { Connection = conn, Transaction = tx };
        var ids = BindExcelTargets(audit);
        audit.Parameters.Add("@obj", SqlDbType.BigInt).Value = original.Owner.ObjectId;
        audit.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        audit.Parameters.Add("@operation", SqlDbType.NVarChar, 32).Value = Intent.OperationId.ToString("N");
        audit.CommandText = "INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "SELECT SYSDATETIME(),@user,N'position',p.id,N'excel_qty_scoped',@operation,@contract,@obj " +
            $"FROM dbo.positions p WHERE p.id IN ({ids})";
        if (SqlDmlCount.Execute(audit) != selected.Length)
            throw new SqlWriteDependencyException("Журнал Excel не содержит весь пакет.");
    }

    private void VerifyExcelQuantityAudit(SqlConnection conn, SqlTransaction tx, CancellationToken token,Guid? operation=null)
    {
        using var cmd = new SqlCommand("""
            SELECT entity_id,object_id,entity FROM dbo.change_log WITH(FORCESEEK)
            WHERE contract_id=@contract AND action=N'excel_qty_scoped' AND
                DATALENGTH(details)=64 AND CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@operation)
            ORDER BY entity_id;
            """, conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Owner.ContractId;
        cmd.Parameters.Add("@operation", SqlDbType.NVarChar, 32).Value = (operation??Intent.OperationId).ToString("N");
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        foreach (var position in selected)
            if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != position ||
                SqlInteger.ReadInt64(reader, 1) != original.Owner.ObjectId || reader.GetString(2) != "position")
                throw new SqlWriteDependencyException("Неподтверждённая запись журнала Excel.");
        if (reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Неоднозначный журнал Excel.");
    }
}
