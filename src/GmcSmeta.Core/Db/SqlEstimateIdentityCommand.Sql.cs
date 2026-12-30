using System.Buffers.Binary;
using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    private int HeaderBytes => SqlWriteGeneratedIds.PayloadBytes(selected.Length);
    private int ProofBytes => checked(HeaderBytes + selected.Length * 2 * sizeof(long));
    internal sealed record CatalogDelta(long? Before, long? After);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        Require(intent);
        if (IsPermanentSectionDelete) return ApplySectionDelete(conn,tx);
        if (resize is not null) return ApplyResize(conn,tx);
        if (IsExcelReplacement) return ApplyExcelReplacementAndRecord(conn, tx, intent);
        if (excelQuantity is not null) return ApplyExcelQuantityAndRecord(conn, tx, intent);
        using (var slot = new SqlCommand(SqlWriteGeneratedIds.RequireFixtureColumnSql, conn, tx)) slot.ExecuteNonQuery();
        var prior = previous is { } history ? ReadProof(conn, tx, history, default) : null;
        var catalogKeys = new Dictionary<long, SqlWriteValue>();
        var catalogs = selected.ToDictionary(id => id, id => prior is null
            ? new CatalogDelta((long?)before[id].Catalog.Value, (long?)before[id].Catalog.Value)
            : new CatalogDelta(prior[id].After, prior[id].Before));
        if(linkedRetainedLabel is {} retained && (!catalogs.TryGetValue(retained.Root,out var bound)||bound.Before!=retained.Bound||bound.After!=retained.Bound))
            throw new SqlWriteDependencyException("Exact retained spelling catalog history required.");
        if(linkedExistingKeyLabel is {} existingKey&&(!catalogs.TryGetValue(existingKey.Root,out var existingDelta)||
            !existingKey.MatchesCatalogs(before[existingKey.Root],after[existingKey.Root],existingDelta,beforeDml:true,inverse:previous is not null)))
            throw new SqlWriteDependencyException("Exact existing-key name catalog history required.");
        if(linkedNewKeyLabel is {} newKey&&(!catalogs.TryGetValue(newKey.Root,out var newDelta)||
            !newKey.MatchesCatalogs(before[newKey.Root],after[newKey.Root],newDelta,beforeDml:true,inverse:previous is not null)))
            throw new SqlWriteDependencyException("Exact new-key name catalog history required.");
        RequireCurrent(conn, tx, before, catalogs.ToDictionary(p => p.Key, p => p.Value.Before), default);
        RequireAreaProtection(conn, tx);
        if (groupKey is not null || summaryGroupKey is not null) RequireGroup(conn, tx, terminal: false);
        if (previous is not null)
            Restore(conn, tx, catalogs);
        else if(tx.IsolationLevel==IsolationLevel.ReadCommitted && OrdinaryCompanyGroupLabelWrites() is {} groupLabels)
            ApplyOrdinaryCompanyGroupLabels(conn,tx,groupLabels,catalogs,catalogKeys);
        else
        {
            var assigned = new Dictionary<long, long?>();
            foreach (var id in selected)
            {
                if (OwnedFields(id).All(f => Value(before[id], f).Equals(Value(after[id], f)))) continue;
                SqlServerDatabase.SaveResult saved;
                if (field == "area_manual")
                    saved = SqlServerDatabase.SaveSpecialCellCore(conn, tx, id, original.Owner.ContractId,
                        field, "", after[id].Manual.Value is double m ? Convert.ToDecimal(m) : null, "", out _, out _,
                        nativeManual: after[id].Manual.Value as double?, scoped: true);
                else if (field == "qty")
                {
                    var input = ForwardQuantityInput ?? throw new InvalidOperationException("Missing prepared quantity input.");
                    var error = SqlServerDatabase.ValidateCellInput(field, input, out var numeric, out var trimmed, out var number);
                    if (error is not null) throw new SqlWriteDependencyException(error);
                    saved = SqlServerDatabase.SaveCellCore(conn, tx, id, original.Owner.ContractId, field,
                        input, numeric, trimmed, number, "", out _, scopedQuantity: (after[id].Quantity, Value(after[id], "formula_qty")));
                }
                else
                {
                    var input = after[id].Name.Value as string ?? "";
                    if (field == "unit") input = after[id].Unit.Value as string ?? "";
                    saved = SqlServerDatabase.SaveCellCore(conn, tx, id, original.Owner.ContractId, field,
                        input, false, input, null, "", out _, assignedCatalogs: assigned, assignedCatalogKeys: catalogKeys, requiredCatalogId:RequiredExistingKeyForwardCatalogId??RetainedCatalogId,requireNewCatalog:RequiresNewKeyForwardCatalog);
                }
                if (!saved.Saved) throw new SqlWriteDependencyException(saved.Error ?? "Правка КП отклонена.");
            }
            foreach (var pair in assigned) catalogs[pair.Key] = catalogs[pair.Key] with { After = pair.Value };
        }
        if(linkedRetainedLabel is {} retainedTerminal && (!catalogs.TryGetValue(retainedTerminal.Root,out var boundTerminal)||boundTerminal.Before!=retainedTerminal.Bound||boundTerminal.After!=retainedTerminal.Bound))
            throw new SqlWriteDependencyException("Exact retained spelling terminal catalog required.");
        if(linkedExistingKeyLabel is {} existingTerminal&&(!catalogs.TryGetValue(existingTerminal.Root,out var terminalDelta)||
            !existingTerminal.MatchesCatalogs(before[existingTerminal.Root],after[existingTerminal.Root],terminalDelta)))
            throw new SqlWriteDependencyException("Exact existing-key name terminal catalog required.");
        if(linkedNewKeyLabel is {} newTerminal&&(!catalogs.TryGetValue(newTerminal.Root,out var newTerminalDelta)||
            !newTerminal.MatchesCatalogs(before[newTerminal.Root],after[newTerminal.Root],newTerminalDelta)))
            throw new SqlWriteDependencyException("Exact new-key name terminal catalog required.");
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = EncodeProof(catalogs) };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        RequireCurrent(conn, tx, after, catalogs.ToDictionary(p => p.Key, p => p.Value.After), default);
        RequireAreaProtection(conn, tx);
        if (groupKey is not null || summaryGroupKey is not null) RequireGroup(conn, tx, terminal: true);
        RequireAssignments(conn, tx, catalogs, catalogKeys);
        var proof = ReadProof(conn, tx, new(intent), default);
        if (catalogs.Any(p => !proof.TryGetValue(p.Key, out var actual) || actual != p.Value))
            throw new SqlWriteDependencyException("Изменена защищённая привязка каталога.");
        return receipt;
    }

    internal sealed record GroupLabelWrite(Row Before,Row After,string? CatalogKey);

    // Exactly the reviewed standalone group label scope; no new write
    // authorization. A normalized Same group can still contain different
    // catalog keys. Preserve the old ordered resolver for that unusual case.
    internal IReadOnlyList<GroupLabelWrite>? OrdinaryCompanyGroupLabelWrites()
    {
        if(CompanyFinancialGroupLabelIds(original) is not {} ids)return null;
        var edits=new List<GroupLabelWrite>(ids.Count);
        foreach(var id in ids)
        {
            var old=before[id];var next=after[id];
            if(Value(old,field).Equals(Value(next,field)))continue;
            var name=next.Name.Value as string??"";
            var key=string.IsNullOrWhiteSpace(name)?null:Catalog.Key(name,next.Unit.Value as string??"");
            edits.Add(new(old,next,key));
        }
        return edits.Count>0 && edits.Select(e=>e.CatalogKey).Distinct(StringComparer.Ordinal).Count()==1?edits:null;
    }

    private void ApplyOrdinaryCompanyGroupLabels(SqlConnection conn,SqlTransaction tx,IReadOnlyList<GroupLabelWrite> edits,
        Dictionary<long,CatalogDelta> catalogs,Dictionary<long,SqlWriteValue> catalogKeys)
    {
        long? assigned=null;
        string? nativeKey=null;
        using(StartupTrace.LiveMeasure(IsSummaryGroupText?"s01_sql_summary_group_label_catalog":"s01_sql_kp_group_label_catalog"))
        if(edits[0].CatalogKey is {} key)
        {
            // Exactly the existing normalized unique-key resolver and held
            // native range. Use the same first edited label for a new item.
            var first=edits[0].After;
            assigned=SqlServerDatabase.ResolveCellCatalog(conn,tx,key,first.Name.Value as string??"",
                first.Unit.Value as string??"",owned:true,resolvedKeys:catalogKeys);
            nativeKey=catalogKeys[assigned.Value].Value as string??throw new InvalidDataException("Missing actual catalog key.");
        }
        using(StartupTrace.LiveMeasure(IsSummaryGroupText?"s01_sql_summary_group_label_batch":"s01_sql_kp_group_label_batch"))
        {
            // One UPDATE and one audit INSERT per changed position, in the
            // original selected order. No set-based trigger change, per-row
            // provider reads, or second transaction/receipt. Every exact
            // count is consumed, including the final result set.
            var commands=edits.Select(edit=>GroupLabelBatchCommand(edit,assigned,nativeKey)).ToArray();
            if(SqlDmlCount.ExecuteBatch(conn,tx,commands).Any(count=>count!=1))
                throw new SqlWriteDependencyException("Неполная запись журнала группового имени или единицы КП.");
        }
        foreach(var edit in edits)catalogs[edit.Before.Id]=catalogs[edit.Before.Id] with {After=assigned};
    }

    internal SqlBatchCommand GroupLabelBatchCommand(GroupLabelWrite edit,long? assigned,string? nativeKey)
    {
        if(field is not ("name" or "unit") || edit.Before.Id!=edit.After.Id ||
            !selectedIds.Contains(edit.Before.Id) || before[edit.Before.Id]!=edit.Before || after[edit.Before.Id]!=edit.After ||
            Value(edit.Before,field).Equals(Value(edit.After,field)) ||
            (edit.CatalogKey is null)!=(assigned is null) || (assigned is null)!=(nativeKey is null) || assigned is <=0 ||
            edit.CatalogKey is {Length:>600} || nativeKey is {Length:>600})
            throw new InvalidOperationException("Exact prepared group label required.");
        var cmd=new SqlBatchCommand($$"""
            DECLARE @title nvarchar(max),@section nvarchar(max);
            SELECT @title=COALESCE(c.name,N''),@section=COALESCE(sy.name,N'')
            FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,FORCESEEK)
            JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id
            JOIN dbo.objects o ON o.id=c.object_id
            WHERE p.id=@id AND p.system_id=@system AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                AND c.id=@contract AND o.id=@object AND c.company_id=@company AND ISNULL(c.locked,0)=0
                AND c.kind=N'kp' AND c.stage_of IS NULL AND ISNULL(c.stage_rest,0)=0 AND ISNULL(o.archived,0)=0
                AND NOT {{SqlServerWorkspace.KpArchiveExistsForContractSql}}
                AND ((p.name IS NULL AND @oldName IS NULL) OR
                    (DATALENGTH(p.name)=DATALENGTH(@oldName) AND CONVERT(varbinary(max),p.name)=CONVERT(varbinary(max),@oldName)))
                AND ((p.unit IS NULL AND @oldUnit IS NULL) OR
                    (DATALENGTH(p.unit)=DATALENGTH(@oldUnit) AND CONVERT(varbinary(max),p.unit)=CONVERT(varbinary(max),@oldUnit)))
                AND (p.catalog_item_id=@oldCatalog OR (p.catalog_item_id IS NULL AND @oldCatalog IS NULL))
                AND (@catalog IS NULL OR EXISTS(SELECT 1 FROM dbo.catalog_items ci WITH(HOLDLOCK,FORCESEEK)
                    WHERE ci.id=@catalog AND DATALENGTH(ci.[key])=DATALENGTH(@catalogKey)
                      AND CONVERT(varbinary(max),ci.[key])=CONVERT(varbinary(max),@catalogKey)));
            IF @@ROWCOUNT<>1 THROW 51007,'Group label native row changed',1;
            UPDATE dbo.positions SET [{{field}}]=@value,catalog_item_id=@catalog WHERE id=@id;
            IF @@ROWCOUNT<>1 THROW 51007,'Group label update count changed',1;
            INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id)
            VALUES (@ts,@user,N'position',@id,N'update',@title+@separator+@section+@separator+@details,@contract,@object)
            """);
        void Add(string name,SqlDbType type,object? value,int size=0)=>
            cmd.Parameters.Add(new SqlParameter(name,type,size){Value=value??DBNull.Value});
        var row=edit.Before;
        Add("@id",SqlDbType.BigInt,row.Id);Add("@system",SqlDbType.BigInt,row.System);
        Add("@contract",SqlDbType.BigInt,original.Owner.ContractId);Add("@object",SqlDbType.BigInt,original.Owner.ObjectId);
        Add("@company",SqlDbType.BigInt,original.Owner.CompanyId);
        Add("@oldName",SqlDbType.NVarChar,row.Name.Value,-1);Add("@oldUnit",SqlDbType.NVarChar,row.Unit.Value,-1);
        Add("@oldCatalog",SqlDbType.BigInt,row.Catalog.Value);Add("@catalog",SqlDbType.BigInt,assigned);
        Add("@catalogKey",SqlDbType.NVarChar,nativeKey,600);
        Add("@value",SqlDbType.NVarChar,Value(edit.After,field).Value,field=="unit"?32:-1);
        Add("@ts",SqlDbType.DateTime2,DateTime.Now);Add("@user",SqlDbType.NVarChar,Environment.UserName,64);
        Add("@separator",SqlDbType.NVarChar,SqlServerDatabase.CellUpdateAuditSeparator,3);
        Add("@details",SqlDbType.NVarChar,SqlServerDatabase.CellUpdateAuditTail(row.Name.Value as string??"",field,
            Value(row,field).Value as string??"",Value(edit.After,field).Value as string??""),-1);
        return cmd;
    }

    private void RequireAreaProtection(SqlConnection conn, SqlTransaction tx)
    {
        foreach (var parent in summaryParents.Where(id => !before[id].Quantity.Equals(after[id].Quantity)).Order())
            SqlServerDatabase.RequireAreaSummaryMutable(conn, tx, parent, original.Owner.ContractId, scoped: true);
    }

    private void RequireCurrent(SqlConnection conn, SqlTransaction tx, IReadOnlyDictionary<long, Row> expected,
        IReadOnlyDictionary<long, long?> catalogs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if ((original.EstimateCells ? SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn, tx, original.Owner.ContractId, token) :
            SqlFinancialGraphOriginal.ReadIdentity(conn, tx, original.Owner.ContractId)) != original.Owner)
            throw new SqlWriteDependencyException("Изменился владелец редактируемого КП.");
        var writing = tx.IsolationLevel == IsolationLevel.ReadCommitted;
        var budget = new SqlFeedProjectionBudget();
        var workScalars=IsExcelReplacement && expected.Values.Any(row=>row.WorkScalarsCaptured);
        foreach (var chunk in expected.Keys.Order().Chunk(128))
        {
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = original.Owner.ContractId;
            var names = chunk.Select((id, i) =>
            {
                var name = "@id" + i;
                cmd.Parameters.Add(name, SqlDbType.BigInt).Value = id;
                return name;
            });
            cmd.CommandText = "SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp," +
                "p.name,p.unit,p.catalog_item_id,p.qty,p.area_manual,p.extra_json,p.formulas," +
                "(SELECT sy.contract_id FROM dbo.positions src JOIN dbo.systems sy ON sy.id=src.system_id WHERE src.id=p.stage_src)" +
                (IsExcelReplacement ? ",p.price,p.purchase_price,p.[order]" : "") +
                (workScalars ? ",p.work_cost,p.work_sell" : "") + " FROM dbo.positions p" +
                (writing ? " WITH(UPDLOCK,HOLDLOCK,FORCESEEK)" : "") +
                " JOIN dbo.systems targetSystem" + (writing ? " WITH(HOLDLOCK,FORCESEEK)" : "") +
                " ON targetSystem.id=p.system_id WHERE targetSystem.contract_id=@owner AND p.id IN (" + string.Join(",", names) + ")" +
                (linkedQuantity is not null ? "\n"+linkedQuantity.CurrentRangeSql(writing,selected[0]) : "") + " ORDER BY p.id;";
            if(linkedQuantity is not null)linkedQuantity.BindCurrentRange(cmd,selected[0]);
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            var index = 0;
            while (reader.Read())
            {
                var actual = SqlEstimateIdentityOriginal.ReadRow(reader, budget);
                if (IsExcelReplacement)
                {
                    SqlWriteValue Native(int ordinal) => SqlWriteValue.From(reader.IsDBNull(ordinal)?null:reader.GetValue(ordinal));
                    actual=actual with {Price=Native(13),Purchase=Native(14),Order=Native(15)};
                    if(workScalars && expected.TryGetValue(actual.Id,out var displayed) && displayed.WorkScalarsCaptured)
                        actual=actual with {WorkScalarsCaptured=true,WorkCost=Native(16),WorkSell=Native(17)};
                }
                if (index >= chunk.Length || actual.Id != chunk[index++]) throw new SqlWriteDependencyException("Изменён состав правки КП.");
                var row = expected[actual.Id];
                if (EvidenceFields(actual.Id).Any(f => !Value(actual, f).Equals(
                        f == "catalog_item_id" && catalogs.TryGetValue(actual.Id, out var catalog)
                            ? SqlWriteValue.From(catalog) : Value(row, f))))
                    throw new SqlWriteDependencyException("Изменены исходные значения или зависимости правки КП.");
            }
            if (index != chunk.Length || reader.NextResult()) throw new SqlWriteDependencyException("Неполный состав правки КП.");
        }
        // The root row alone cannot prove global incoming rest-copy
        // membership. Before DML and after journal insertion, revalidate the
        // exact shared copy/header/ranges using the same native witness.
        if(linkedQuantity?.HasRestCopies==true)
            linkedQuantity.RequireRestCopyCurrent(conn,tx,selected[0],expected[selected[0]].Quantity,token);
        if(linkedRetainedLabel is {} retained)retained.RequireCurrent(conn,tx,expected[selected[0]],token);
        if(linkedExistingKeyLabel is {} existingKey)
            existingKey.RequireCurrent(conn,tx,expected[selected[0]],catalogs.GetValueOrDefault(selected[0]),token);
        if(linkedNewKeyLabel is {} newKey)
            newKey.RequireCurrent(conn,tx,expected[selected[0]],catalogs.GetValueOrDefault(selected[0]),token);
        if (RequiresCompanyCostTabLeaf)
            SqlFinancialGraphCommand.RequireIndependentCompanyRow(conn,tx,original.Owner,selected.Single(),token);
        else if (RequiresStandaloneCostTabLeaf)
            SqlFinancialGraphCommand.RequireIndependentCatalogLeaves(conn,tx,original.Owner,selected,token);
        else if (IsCostTabFamilyText)
        {
            RequireCostTabFamilyRoot(conn,tx,token,pin:writing);
            RequireExcelReplacementFamily(conn,tx,token,pin:writing);
        }
        else if (IsSummaryGroupText)
            RequireSummaryGroupProof(conn,tx,token,writing);
        else if (IsCostTabRootText)
            RequireCostTabLeafReferences(conn, tx, writing, token);
        // Parent membership is a range, not just the previously known IDs.
        // FORCESEEK refuses a missing usable index instead of taking a scan lock.
        foreach (var parent in summaryParents.Order())
        {
            using var cmd = new SqlCommand("SELECT id FROM dbo.positions" +
                (writing ? " WITH(HOLDLOCK,FORCESEEK)" : "") + " WHERE parent_id=@parent ORDER BY id;", conn, tx);
            cmd.Parameters.Add("@parent", SqlDbType.BigInt).Value = parent;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            var ids = before.Values.Where(r => r.Parent == parent).Select(r => r.Id).Order().ToArray();
            var index = 0;
            while (reader.Read())
                if (index >= ids.Length || SqlInteger.ReadInt64(reader, 0) != ids[index++])
                    throw new SqlWriteDependencyException("Изменён состав сводной площади.");
            if (index != ids.Length || reader.NextResult()) throw new SqlWriteDependencyException("Неполный состав сводной площади.");
        }
    }

    // The existing singleton leaf guard also protects every member of an
    // exact Summary group. Bound each native range, including the inverse.
    private void RequireCostTabLeafReferences(SqlConnection conn, SqlTransaction tx, bool writing, CancellationToken token,
        IEnumerable<long>? roots=null)
    {
        foreach (var chunk in (roots??selected).Chunk(128))
        {
            using var references = new SqlCommand { Connection = conn, Transaction = tx };
            BindCostTabLeafReferenceProbe(references,chunk,writing);
            using var cancellation = SqlReadCancellation.Register(references, token);
            if ((int)references.ExecuteScalar()! != 0)
                throw new SqlWriteDependencyException("Строка КП связана с комплектующей, этапом или актом.");
        }
    }

    internal static void BindCostTabLeafReferenceProbe(SqlCommand references,IReadOnlyList<long> selected,bool writing,long? retainedDraftOwner=null,bool retainStageLinks=false)
    {
        if (selected.Count is < 1 or > 128 || selected.Any(id=>id<=0) || selected.Distinct().Count()!=selected.Count)
            throw new SqlWriteDependencyException("Недоступен точный состав строк КП.");
        var hold = writing ? " WITH(HOLDLOCK)" : "";
        var ids = string.Join(",", selected.Select((id,i) =>
        {
            var parameter = "@id" + i;
            references.Parameters.Add(parameter, SqlDbType.BigInt).Value = id;
            return parameter;
        }));
        if(retainStageLinks && retainedDraftOwner is null)throw new SqlWriteDependencyException("Недоступен исходный владелец этапа.");
        if(retainedDraftOwner is <=0)throw new SqlWriteDependencyException("Недоступен исходный владелец КС-2.");
        if(retainedDraftOwner is long owner)references.Parameters.Add("@draftOwner",SqlDbType.BigInt).Value=owner;
        var actGuard=retainedDraftOwner is null ? $"OR EXISTS(SELECT 1 FROM dbo.act_lines{hold} WHERE position_id IN ({ids}))" : $"""
            OR EXISTS(SELECT 1 FROM dbo.act_lines l{hold} WHERE l.position_id IN ({ids}) AND NOT EXISTS(
                SELECT 1 FROM dbo.acts a{hold} WHERE a.id=l.act_id AND a.contract_id=@draftOwner AND a.signed=0))
            OR EXISTS(SELECT 1 FROM dbo.procurement{hold} WHERE position_id IN ({ids}))
            OR EXISTS(SELECT 1 FROM dbo.movements{hold} WHERE position_id IN ({ids}))
            OR EXISTS(SELECT 1 FROM dbo.shipment_lines{hold} WHERE position_id IN ({ids}))
            """;
        references.CommandText = $"""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.positions{hold} WHERE parent_id IN ({ids}))
             {(retainStageLinks?"":$"OR EXISTS(SELECT 1 FROM dbo.positions{hold} WHERE stage_src IN ({ids}))")}
             {actGuard}
             THEN 1 ELSE 0 END;
            """ + (retainedDraftOwner is null?"":$"""
            SELECT l.id,l.position_id,l.qty,l.qty_formula,l.price,l.work_price,l.act_id,a.contract_id,a.signed
            FROM dbo.act_lines l{hold} JOIN dbo.acts a{hold} ON a.id=l.act_id
            WHERE l.position_id IN ({ids}) ORDER BY l.id;
            """);
        if(retainStageLinks)references.CommandText+=$"""
            WITH edges AS (
                SELECT l.stage_src AS selected,l.id AS peer,0 AS outgoing FROM dbo.positions l{hold} WHERE l.stage_src IN ({ids})
                UNION ALL SELECT p.id,p.stage_src,1 FROM dbo.positions p{hold} WHERE p.id IN ({ids}) AND p.stage_src IS NOT NULL)
            SELECT e.selected,e.outgoing,p.id,p.stage_src,p.system_id,sy.stage_sys_src,sy.contract_id,
                c.object_id,c.company_id,c.agreement_id,c.stage_of,c.stage_rest,c.locked,p.parent_id,p.out_of_kp,
                ownSystem.stage_sys_src,c.kind,
                CASE WHEN EXISTS(SELECT 1 FROM dbo.positions child{hold} WHERE child.parent_id=p.id) THEN 1 ELSE 0 END,p.*
            FROM edges e LEFT JOIN dbo.positions p{hold} ON p.id=e.peer
            LEFT JOIN dbo.systems sy{hold} ON sy.id=p.system_id LEFT JOIN dbo.contracts c{hold} ON c.id=sy.contract_id
            JOIN dbo.positions own{hold} ON own.id=e.selected JOIN dbo.systems ownSystem{hold} ON ownSystem.id=own.system_id
            ORDER BY e.selected,e.outgoing,e.peer;
            """;
    }

    private void RequireGroup(SqlConnection conn, SqlTransaction tx, bool terminal)
    {
        // The existing exclusive contract-membership scope serializes group
        // changes; do not retain SQL range locks on unrelated peer rows.
        using var cmd = new SqlCommand("""
            SELECT TOP(@limit) p.id,p.name,p.unit FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@owner AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0 ORDER BY p.id;
            """, conn, tx);
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = original.Owner.ContractId;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = EstimateDragPlan.MaxPositions + 1;
        using var reader = cmd.ExecuteReader(); var ids = new List<long>(); var count = 0;
        var budget = new SqlFeedProjectionBudget();
        while (reader.Read())
        {
            if (++count > EstimateDragPlan.MaxPositions) throw new SqlWriteDependencyException("Группа КП слишком велика.");
            budget.Charge(reader, 1); budget.Charge(reader, 2);
            if (MatchesIdentityGroup(reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)))
                ids.Add(SqlInteger.ReadInt64(reader, 0));
        }
        var expected = terminal ? selected.Where(id =>
            MatchesIdentityGroup(after[id].Name.Value as string, after[id].Unit.Value as string)) : selected;
        if (!ids.SequenceEqual(expected) || reader.NextResult()) throw new SqlWriteDependencyException("Изменился состав группы КП.");
    }

    private void Restore(SqlConnection conn, SqlTransaction tx, IReadOnlyDictionary<long, CatalogDelta> catalogs)
    {
        foreach (var id in before.Keys.Order())
        {
            var changes = OwnedFields(id).Where(f => !Value(before[id], f).Equals(Value(after[id], f))).ToArray();
            if (changes.Length == 0) continue;
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            var set = changes.Where(f => f != "formula_qty").Select(f =>
            {
                var parameter = f is "name" or "unit" ? cmd.Parameters.Add("@" + f, SqlDbType.NVarChar, f == "unit" ? 32 : -1)
                    : cmd.Parameters.Add("@" + f, SqlDbType.Float);
                parameter.Value = Value(after[id], f).Value ?? DBNull.Value;
                return "[" + f + "]=@" + f;
            }).ToList();
            if (changes.Contains("formula_qty"))
            {
                using var read = new SqlCommand("SELECT formulas FROM dbo.positions WITH(UPDLOCK,HOLDLOCK,FORCESEEK) WHERE id=@id;", conn, tx);
                read.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                using var reader = read.ExecuteReader();
                var budget = new SqlFeedProjectionBudget();
                if (!reader.Read()) throw new SqlWriteDependencyException("Исчезла карта формул собственной отмены.");
                budget.Charge(reader, 0);
                var map = SqlWriteValue.From(reader.IsDBNull(0) ? null : reader.GetString(0));
                if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous formula map.");
                var patched = SqlFormulaKeyEvidence.Patch(map, "qty", Value(before[id], "formula_qty"), Value(after[id], "formula_qty"));
                set.Add("formulas=@map");
                cmd.Parameters.Add("@map", SqlDbType.NVarChar, -1).Value = patched.Value ?? DBNull.Value;
            }
            if (selectedIds.Contains(id) && field is ("name" or "unit"))
            {
                set.Add("catalog_item_id=@catalog");
                cmd.Parameters.Add("@catalog", SqlDbType.BigInt).Value = (object?)catalogs[id].After ?? DBNull.Value;
            }
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.CommandText = "UPDATE dbo.positions SET " + string.Join(",", set) + " WHERE id=@id;";
            if (SqlDmlCount.Execute(cmd) != 1) throw new SqlWriteDependencyException("Исчезла строка собственной отмены.");
        }
        SqlServerDatabase.WriteFinancialRestoreAudit(conn, tx, original.Owner.ContractId, original.Owner.ObjectId,
            Intent.Changes.Where(c => !c.Expected.Equals(c.Desired)).ToArray());
    }

    private void RequireAssignments(SqlConnection conn, SqlTransaction tx, IReadOnlyDictionary<long, CatalogDelta> catalogs,
        IReadOnlyDictionary<long, SqlWriteValue> catalogKeys)
    {
        if (field is not ("name" or "unit") || previous is not null) return;
        foreach (var id in selected.Where(id => !Value(before[id], field).Equals(Value(after[id], field))))
        {
            var row = after[id]; var name = row.Name.Value as string ?? ""; var unit = row.Unit.Value as string ?? "";
            var catalog = catalogs[id].After;
            if (string.IsNullOrWhiteSpace(name))
            {
                if (catalog is not null) throw new SqlWriteDependencyException("Пустому имени назначен каталог.");
                continue;
            }
            if (catalog is null || !catalogKeys.ContainsKey(catalog.Value)) throw new SqlWriteDependencyException("Нет исходного ключа каталога.");
        }
        foreach (var pair in catalogKeys)
        {
            using var cmd = new SqlCommand("SELECT [key] FROM dbo.catalog_items WITH(HOLDLOCK,FORCESEEK) WHERE id=@id;", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = pair.Key;
            using var reader = cmd.ExecuteReader(); var witness = new SqlNativeValueWitness();
            // Legacy resolves by normalized key; the existing dictionary's
            // spelling can differ from the current input and must survive.
            if (!reader.Read() || !witness.Matches(reader, 0, pair.Value) || reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Не подтверждён назначенный ключ каталога.");
        }
    }

    // The full published snapshot already contains these native position rows. Read all
    // own catalog assignments and reverse links together instead of reloading each row.
    internal static IReadOnlySet<Guid> VerifyRootTextBatch(SqlConnection conn, SqlTransaction tx,
        SqlEstimateIdentityOriginal observed, (SqlEstimateIdentityCommand Command, SqlWriteReceipt Receipt)[] writes,
        CancellationToken token,SqlFinancialGraphOriginal? currentCompany = null,MixedTextNumberReadback? laterNumber=null,
        SqlFinancialGraphCommand.FinancialIdentityPairReadback? companyPair=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var verified = new HashSet<Guid>();
        if (writes.Length is 0 or > SqlWriteQueueMode.MaxPendingCommands ||
            writes.Any(w => !w.Command.IsIndependentRootText && !w.Command.IsOrdinaryManualArea) ||
            writes.Select(w => w.Command.selected[0]).Distinct().Count() != writes.Length) return verified;
        var proofs=ReadSingleRowProofBatch(conn,tx,writes,writes.Any(w=>w.Command.IsCostTabRootText),token);
        if(proofs is null) return verified;
        // A kind switch is more than the old incoming-edge bit: prove the
        // standalone roots' complete independent range, including procurement
        // absence. One batch reuses the same guarded native reader as DML.
        var standalone=writes.Where(w=>w.Command.RequiresStandaloneCostTabLeaf && w.Command.original.Owner==observed.Owner).ToArray();
        bool standaloneProof=false;
        if(standalone.Length!=0)
            try
            {
                SqlFinancialGraphCommand.RequireIndependentCatalogLeaves(conn,tx,observed.Owner,
                    standalone.Select(w=>w.Command.selected[0]).ToArray(),token);
                standaloneProof=true;
            }
            catch(SqlWriteDependencyException) { /* verify unaffected commands separately below */ }
        for(var i=0;i<writes.Length;i++)
        {
            var (command,receipt)=writes[i];
            SqlWriteValue? ownMap=null;
            if(laterNumber is {} later && ReferenceEquals(later.Text.Adapter,command))
            {
                if(!ReferenceEquals(later.TextResult.Receipt,receipt) || (ownMap=later.TerminalMap(observed)) is null)continue;
            }
            if(companyPair is {} pair && ReferenceEquals(pair.Text,command))
            {
                if(!ReferenceEquals(pair.TextReceipt,receipt) || (ownMap=pair.TerminalMap(observed)) is null)continue;
            }
            if(proofs[i] is { } proof && (command.IsOrdinaryManualArea
                ? command.MatchesOrdinaryManualAreaReadback(receipt,observed,proof.Payload)
                : command.MatchesRootTextReceiptCore(receipt,observed,proof.Payload,proof.HasReferences,currentCompany,standaloneProof,ownMap)))
                verified.Add(command.Intent.OperationId);
        }
        // Normally the authoritative graph in this same Snapshot already
        // proved the independent company rows. Without it, use the existing
        // exact receipt path rather than publish an incomplete proof.
        if (currentCompany is null || !standaloneProof)
            foreach (var (command,receipt) in writes.Where(w=>!verified.Contains(w.Receipt.OperationId) &&
                (currentCompany is null && w.Command.RequiresCompanyCostTabLeaf || !standaloneProof && w.Command.RequiresStandaloneCostTabLeaf)))
                try
                {
                    if (receipt.OperationId==command.Intent.OperationId && receipt.ClientSessionId==command.Intent.ClientSessionId &&
                        receipt.RequestFingerprint==command.Intent.RequestFingerprint && receipt.Changes.Count==command.Intent.Changes.Count &&
                        command.ReadReceiptValues(conn,tx,observed.Owner.ContractId,token) is { } values &&
                        receipt.Changes.All(c=>values.TryGetValue(c.Target,out var value) && value.Equals(c.After)))
                        verified.Add(receipt.OperationId);
                }
                catch (SqlWriteDependencyException) { /* a new dependency superseded this confirmed row */ }
        return verified;
    }

    // The existing one-row identity journal projection is also sufficient
    // for a company quantity FIFO. Each ordinal retains its own protected
    // request identity and sized payload; only text edits need reverse links.
    private static (byte[] Payload,bool HasReferences)?[]? ReadSingleRowProofBatch(SqlConnection conn,SqlTransaction tx,
        (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes,bool readIncomingLinks,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(!SingleRowProofBatchShape(writes)) return null;
        using var cmd=new SqlCommand { Connection=conn,Transaction=tx };
        var parameters=writes.Select((w,i)=>
        {
            cmd.Parameters.Add("@op"+i,SqlDbType.UniqueIdentifier).Value=w.Command.Intent.OperationId;
            cmd.Parameters.Add("@id"+i,SqlDbType.BigInt).Value=w.Command.selected[0];
            return $"({i},@op{i},@id{i})";
        }).ToArray();
        cmd.Parameters.Add("@size",SqlDbType.Int).Value=writes[0].Command.ProofBytes;
        var links=readIncomingLinks
            ? "CASE WHEN EXISTS(SELECT 1 FROM dbo.positions p WHERE p.parent_id=q.id) OR EXISTS(SELECT 1 FROM dbo.positions s WHERE s.stage_src=q.id) " +
              "OR EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=q.id) THEN 1 ELSE 0 END" : "0";
        cmd.CommandText="SELECT q.n,w.client_session_id,w.request_hash," +
            "CASE WHEN DATALENGTH(w.generated_identity)=@size THEN w.generated_identity END,"+links+
            " FROM (VALUES "+string.Join(",",parameters)+") q(n,op,id) "+
            "JOIN dbo.gmc_write_operations w ON w.operation_id=q.op WHERE w.receipt_version=1 AND w.outcome=1 ORDER BY q.n;";
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        return DecodeSingleRowProofBatch(reader,writes,token);
    }

    private static bool SingleRowProofBatchShape((SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes) =>
        writes.Length is >=1 and <=SqlWriteQueueMode.MaxPendingCommands && writes.All(w=>w.Command.selected.Length==1) &&
        writes.Select(w=>w.Command.selected[0]).Distinct().Count()==writes.Length &&
        writes.Select(w=>w.Command.Intent.OperationId).Distinct().Count()==writes.Length;

    // No ordering by GUID/row identity, duplicate ordinals or partial artifact
    // may stand in for the accepted FIFO. Root text may use a matching subset;
    // company quantity requires EVERY exact row before retaining its graph.
    internal static (byte[] Payload,bool HasReferences)?[]? DecodeSingleRowProofBatch(System.Data.Common.DbDataReader reader,
        (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes,CancellationToken token)
    {
        if(!SingleRowProofBatchShape(writes) || reader.FieldCount!=5 || reader.GetFieldType(0)!=typeof(int) ||
            reader.GetFieldType(1)!=typeof(Guid) || reader.GetFieldType(2)!=typeof(byte[]) ||
            reader.GetFieldType(3)!=typeof(byte[]) || reader.GetFieldType(4)!=typeof(int)) return null;
        var verified=new (byte[] Payload,bool HasReferences)?[writes.Length];
        var previous=-1;
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(reader.IsDBNull(0)) return null;
            var ordinal=reader.GetInt32(0);
            if(ordinal<=previous || ordinal>=writes.Length) return null;
            previous=ordinal;
            var intent=writes[ordinal].Command.Intent;
            if(reader.IsDBNull(1) || reader.GetGuid(1)!=intent.ClientSessionId || reader.IsDBNull(2) ||
                reader.GetValue(2) is not byte[] hash || !hash.AsSpan().SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)) ||
                reader.IsDBNull(4) || reader.GetInt32(4) is not (0 or 1)) continue;
            try
            {
                if(SqlWriteGeneratedIds.DecodePayloadValue(reader,3,writes[ordinal].Command.ProofBytes) is { } payload)
                    verified[ordinal]=(payload,reader.GetInt32(4)!=0);
            }
            catch(InvalidDataException) { /* this ordinal cannot authorize publication */ }
        }
        token.ThrowIfCancellationRequested();
        return reader.NextResult() ? null : verified;
    }

    internal bool IsOrdinaryManualArea => this.field=="area_manual" && previous is null &&
        groupKey is null && summaryGroupKey is null && Intent.AtomicGroupId is null && selected is [var id] &&
        before.Count==1 && after.Count==1 && PlainTextNumberOwner(original) &&
        original.Rows.TryGetValue(id,out var row) && row is {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} &&
        !original.HasChildren(id) && !SqlEstimateIdentityOriginal.Summary(row) && before[id]==row &&
        Intent.Changes is [{Target:{Entity:SqlWriteEntity.Position,Field:"area_manual"} target} delta] &&
        target.Id==id && delta.Expected.Value is (null or double) && delta.Desired.Value is (null or double) &&
        delta.Expected.Equals(row.Manual) && delta.Desired.Equals(after[id].Manual) &&
        !delta.Expected.Equals(delta.Desired) && after[id]==(row with {Manual=delta.Desired});

    internal bool MatchesOrdinaryManualAreaSource(SqlEstimateIdentityOriginal source,long id) =>
        IsOrdinaryManualArea && ReferenceEquals(original,source) && selected[0]==id;

    // Area is not identity text. Its existing mandatory catalog artifact
    // must contain the same native catalog before and after the operation.
    internal bool ConfirmsOrdinaryManualArea(SqlWriteReceipt receipt)
    {
        if(!IsOrdinaryManualArea || receipt.OperationId!=Intent.OperationId ||
            receipt.ClientSessionId!=Intent.ClientSessionId || receipt.RequestFingerprint!=Intent.RequestFingerprint ||
            receipt.Changes is not [var delta] || delta.Target!=Intent.Changes[0].Target ||
            !delta.Before.Equals(Intent.Changes[0].Expected) || !delta.After.Equals(Intent.Changes[0].Desired) ||
            receipt.GeneratedIdentity is not {} payload)return false;
        try
        {
            var id=selected[0];var proof=DecodeProof(payload,new(Intent));
            return proof.Count==1 && proof.TryGetValue(id,out var catalog) &&
                catalog.Before==catalog.After && before[id].Catalog.MatchesNative(catalog.Before);
        }
        catch(InvalidDataException){return false;}
    }

    private bool MatchesOrdinaryManualAreaReadback(SqlWriteReceipt receipt,SqlEstimateIdentityOriginal observed,byte[] payload)
    {
        if(!ConfirmsOrdinaryManualArea(receipt) || !payload.AsSpan().SequenceEqual(receipt.GeneratedIdentity) ||
            observed.Owner!=original.Owner || observed.Nonce!=original.Nonce || !observed.EstimateCells ||
            observed.HasChildren(selected[0]) || !observed.Rows.TryGetValue(selected[0],out var row))return false;
        // The authoritative snapshot includes the untouched catalog even
        // though it is not itself changed or locked by the area writer.
        return row.Catalog.Equals(before[row.Id].Catalog) &&
            EvidenceFields(row.Id).All(f=>Value(row,f).Equals(Value(after[row.Id],f)));
    }

    private bool IsIndependentRootText => !IsLinkedRetainedCatalogText && !IsLinkedExistingKeyText && !IsCostTabFamilyText && !IsLinkedNewKeyText && previous is null && groupKey is null && selected.Length == 1 && Intent.Changes.Count == 1 &&
        (IsCostTabRootText ? SupportsCostTabRootText(original, selected[0], this.field) && !original.HasChildren(selected[0])
                          : SupportsEstimateTextBurst(original, selected[0], this.field));

    // Only the ordinary, explicit native root owns its own text/catalog.
    // The local FIFO may serialize these two independent edits; SQL must still
    // take the real exclusive contract membership fence for grouped readers.
    internal bool MatchesOrdinaryTextQueueOriginal(SqlEstimateIdentityOriginal source,long id,string inputField) =>
        IsIndependentRootText && ReferenceEquals(original,source) && selected[0]==id && field==inputField &&
        SupportsCostTabRootText(source,id,inputField) && !source.HasChildren(id);

    internal static bool CanFollowOrdinaryTextQueue(SqlWritePreparedCommand earlier,SqlWritePreparedCommand next)
    {
        if(earlier.Adapter is not SqlEstimateIdentityCommand first || next.Adapter is not SqlEstimateIdentityCommand second ||
            !ReferenceEquals(first.Intent,earlier.Intent) || !ReferenceEquals(second.Intent,next.Intent) ||
            first.selected.Length!=1 || second.selected.Length!=1 ||
            !first.MatchesOrdinaryTextQueueOriginal(first.original,first.selected[0],first.field) ||
            !second.MatchesOrdinaryTextQueueOriginal(first.original,second.selected[0],second.field) ||
            first.selected[0]==second.selected[0] || first.Intent.OperationId==second.Intent.OperationId ||
            first.Intent.ClientSessionId!=second.Intent.ClientSessionId) return false;
        return IndependentTextScopes(first.original.Owner,earlier.DomainScope,next.DomainScope);
    }

    // Only callers with actual typed root-text proof may use the serialized
    // contract membership exception. Actual SQL scopes are never modified.
    internal static bool IndependentTextScopes(SqlSectionIdentity owner,SqlWriteScopePlan first,SqlWriteScopePlan next)
    {
        var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,owner.ContractId,SqlWriteScopeRole.Membership);
        return !first.Requests.Any(request=>request.Key!=membership && next.TryGetMode(request.Key,out var mode) &&
            (request.Mode==SqlWriteLockMode.Exclusive||mode==SqlWriteLockMode.Exclusive));
    }

    internal bool MatchesRootTextReceipt(SqlWriteReceipt receipt, SqlEstimateIdentityOriginal observed, byte[] payload, bool hasReferences,
        SqlFinancialGraphOriginal? currentCompany = null, bool standaloneKindProof = false) =>
        MatchesRootTextReceiptCore(receipt,observed,payload,hasReferences,currentCompany,standaloneKindProof,null);

    private bool MatchesRootTextReceiptCore(SqlWriteReceipt receipt,SqlEstimateIdentityOriginal observed,byte[] payload,bool hasReferences,
        SqlFinancialGraphOriginal? currentCompany,bool standaloneKindProof,SqlWriteValue? ownMap)
    {
        if (!IsIndependentRootText || observed.Owner != original.Owner || observed.Nonce != original.Nonce ||
            observed.EstimateCells != original.EstimateCells || receipt.OperationId != Intent.OperationId ||
            receipt.ClientSessionId != Intent.ClientSessionId || receipt.RequestFingerprint != Intent.RequestFingerprint ||
            IsCostTabRootText && hasReferences || !observed.Rows.TryGetValue(selected[0], out var row) ||
            RequiresStandaloneCostTabLeaf && !standaloneKindProof ||
            RequiresCompanyCostTabLeaf && (currentCompany is null ||
                !SqlServerCostSummary.MatchesSummaryCompanyRenameSource(observed,currentCompany,row.Id,row.System,
                    row.Name.Value as string ?? "",row.Unit.Value as string ?? ""))) return false;
        try
        {
            var catalog = DecodeProof(payload, new(Intent))[row.Id];
            return before[row.Id].Catalog.MatchesNative(catalog.Before) &&
                after.All(pair => observed.Rows.TryGetValue(pair.Key, out var current) && EvidenceFields(pair.Key).All(f =>
                    f == "catalog_item_id" ? current.Catalog.MatchesNative(catalog.After) :
                        Value(current,f).Equals(f=="formulas" && ownMap is not null?ownMap:Value(pair.Value,f))));
        }
        catch (InvalidDataException) { return false; }
    }

    // A group inverse drops the original Same selector, but retains the
    // exact selected IDs and protected prior operation from CreateInverse.
    // Only the ordinary physical KP name/unit gesture owns this recovery.
    private bool OrdinaryGroupTextShape => original.EstimateCells && !IsCostTabRootText &&
        this.field is ("name" or "unit") && selected.Length>1 && Intent.AtomicGroupId is not null &&
        original.Owner is {Schema32Fixture:true,Kind:"kp",Form:"" or "kp",Locked:false,CompanyId:null or >0,
            AgreementId:null,BaseContractId:null,StageOf:null,AnnexNumber:""} &&
        before.Count==selected.Length && after.Count==selected.Length &&
        before.Values.All(r=>r is {Parent:null,StageSource:null,SourceOwner:null,Outside:not true});

    private bool IsOrdinaryEstimateGroupText => OrdinaryGroupTextShape && !IsSummaryGroupText &&
        (groupKey is not null && previous is null || groupKey is null && previous is not null);

    // The existing Summary family/draft/stage writer owns those separate
    // native witnesses. Only its actual forward independent leaf command
    // may share the bounded ordinary KP DML and retained label projection.
    private bool IsOrdinarySummaryGroupText => OrdinaryGroupTextShape && IsSummaryGroupText &&
        groupKey is null && summaryGroupKey is not null && previous is null &&
        summaryGroupDraft is null && summaryGroupFamilies is {Count:0};

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadReceiptValues(SqlConnection conn, SqlTransaction tx,
        long contract, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (contract != original.Owner.ContractId) return null;
        try
        {
            if (IsPermanentSectionDelete) return ReadSectionDeletionReceipt(conn,tx,token);
            if (resize is not null)
            {
                RequireResizeReceipt(conn,tx,new(Intent),resizeResult,token);
                return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
            }
            var proof = ReadProof(conn, tx, new(Intent), token);
            if(linkedRetainedLabel is {} retained && (!proof.TryGetValue(retained.Root,out var bound)||bound.Before!=retained.Bound||bound.After!=retained.Bound))return null;
            if(linkedExistingKeyLabel is {} existingKey&&(!proof.TryGetValue(existingKey.Root,out var existingDelta)||
                !existingKey.MatchesCatalogs(before[existingKey.Root],after[existingKey.Root],existingDelta)))return null;
            if(linkedNewKeyLabel is {} newKey&&(!proof.TryGetValue(newKey.Root,out var newDelta)||
                !newKey.MatchesCatalogs(before[newKey.Root],after[newKey.Root],newDelta)))return null;
            try
            {
                RequireCurrent(conn, tx, after, proof.ToDictionary(p => p.Key, p => p.Value.After), token);
            }
            catch (SqlWriteDependencyException) when (IsOrdinaryEstimateGroupText)
            {
                // The protected journal proof was read successfully. A peer
                // superseded the native postimage; publish the canonical read
                // without claiming this inverse is still available.
                return null;
            }
            if (IsExcelReplacement)
                RequireExcelReplacementReceiptPostimage(conn,tx,proof,token);
            if (IsExcelQuantityBatch)
            {
                RequireExcelQuantityTargets(conn, tx, token);
                RequireReviewedExcelFamily(conn,tx,token);
                VerifyExcelQuantityAudit(conn, tx, token);
            }
            return Intent.Changes.ToDictionary(c => c.Target, c => c.Desired);
        }
        catch (SqlWriteDependencyException) when (linkedQuantity?.HasRestCopies==true || IsPermanentSectionDelete || resize is not null || IsExcelQuantityBatch || IsExcelReplacement || IsCostTabFamilyText || IsSummaryGroupText || RequiresCompanyCostTabLeaf || RequiresStandaloneCostTabLeaf || IsLinkedRetainedCatalogText || IsLinkedExistingKeyText || IsLinkedNewKeyText)
        {
            // An authentic copied receipt may have a superseded postimage.
            // Keep the full canonical Snapshot readable, but don't retain
            // this history or derive an inverse from a mismatched root/copy.
            return null;
        }
        catch (SqlException error) when (((IsPermanentSectionDelete || resize is not null || IsExcelQuantityBatch || IsExcelReplacement || IsCostTabFamilyText || IsLinkedRetainedCatalogText || IsLinkedExistingKeyText || IsLinkedNewKeyText) && error.Number is 51007 or 8622) || IsLinkedNewKeyText && error.Number==51006)
        {
            // A confirmed transaction can already have been superseded. Let
            // canonical readback retire this history rather than retrying SQL.
            return null;
        }
    }

    internal byte[] EncodeProof(IReadOnlyDictionary<long, CatalogDelta> catalogs)
    {
        var payload = new byte[ProofBytes];
        SqlWriteGeneratedIds.Encode(Intent, Nonce, selected).CopyTo(payload, 0);
        for (var i = 0; i < selected.Length; i++)
        {
            var delta = catalogs[selected[i]];
            if (delta.Before is <= 0 || delta.After is <= 0) throw new InvalidDataException("Invalid catalog identity.");
            BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(HeaderBytes + i * 16), delta.Before ?? 0);
            BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(HeaderBytes + i * 16 + 8), delta.After ?? 0);
        }
        return payload;
    }

    internal IReadOnlyDictionary<long, CatalogDelta> DecodeProof(byte[] payload, SqlWriteGeneratedIds.RequestIdentity identity)
    {
        if (payload.Length != ProofBytes || !SqlWriteGeneratedIds.Decode(payload[..HeaderBytes], identity, Nonce, selected.Length).SequenceEqual(selected))
            throw new InvalidDataException("Wrong estimate catalog artifact.");
        long? Id(int offset)
        {
            var id = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(offset));
            return id switch { < 0 => throw new InvalidDataException("Invalid catalog identity."), 0 => null, _ => id };
        }
        return selected.Select((id, i) => (id, delta: new CatalogDelta(Id(HeaderBytes + i * 16), Id(HeaderBytes + i * 16 + 8))))
            .ToDictionary(p => p.id, p => p.delta);
    }

    private IReadOnlyDictionary<long, CatalogDelta> ReadProof(SqlConnection conn, SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity identity, CancellationToken token)
    {
        // The identity command always owns a mandatory protected catalog artifact.
        // Reuse the static, native slot-checked reader for forward, inverse and readback.
        var payload = SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, identity, ProofBytes, token)
            ?? throw new InvalidDataException("Missing estimate catalog artifact.");
        return DecodeProof(payload, identity);
    }
}
