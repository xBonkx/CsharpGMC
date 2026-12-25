using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    private sealed record ClipboardRoot(CopiedRow Row,long CatalogId,int? ParentOrdinal=null);
    private readonly ClipboardRoot? clipboard;
    internal bool IsClipboardInsert => clipboard is not null || batch is not null;

    internal static bool SupportsFirstClipboard(Original empty,IReadOnlyList<CopiedRow> rows) =>
        rows.All(r=>r.Children is not {Count:>0}) && SupportsFirstClipboardShape(empty,rows);

    private static bool SupportsFirstClipboardShape(Original empty,IReadOnlyList<CopiedRow> rows) =>
        empty.SystemId==0 && empty.ParentSystemId is null && Members(empty).Count==0 && empty.RequiresProtectedIdentity &&
        Admitted(empty.Identity) && rows.Count is >0 and <SqlPositionOrderOriginal.MaxPositions &&
        rows.Sum(r=>1L+(r.Children?.Count??0))<SqlPositionOrderOriginal.MaxPositions &&
        rows.All(r=>r is FirstFormulaCopy proved ? proved.Unchanged && proved.Epoch==empty.Identity.ProtocolEpoch :
            r.GetType()==typeof(CopiedRow) && PlainDisplayRoot(r)) &&
        (!rows.Any(r=>r is FirstFormulaCopy) || rows.All(r=>r is FirstFormulaCopy || HasMaterialClipboardRootShape(r))) &&
        SqlServerDatabase.ValidateCopiedRows(rows) is null;

    internal static SqlRootPositionInsertCommand CreateOwnedFirstClipboard(string nonce,Original empty,IReadOnlyList<CopiedRow> rows,
        IReadOnlyList<long> catalog,Guid operation,Guid owner)
    {
        if (!SupportsFirstClipboard(empty,rows) || rows.Count!=catalog.Count || catalog.Any(id=>id<=0))
            throw new SqlWriteDependencyException("Для первого раздела нужны плоские обычные строки с существующей номенклатурой.");
        return new(nonce,empty with {Members=null},operation,owner,
            batch:rows.Select((r,i)=>new ClipboardRoot(r with {Children=null},catalog[i])).ToArray());
    }

    // External table paste may register exact absent catalog keys just like
    // an ordinary existing-section paste. Internal rows use the separately
    // verified, explicitly reviewed source path below.
    internal static SqlRootPositionInsertCommand CreateOwnedFirstExcelClipboardTable(string nonce,Original empty,IReadOnlyList<CopiedRow> rows,
        IReadOnlyList<long> catalog,Guid operation,Guid owner)
    {
        if(!SupportsFirstClipboard(empty,rows) || rows.Count!=catalog.Count || catalog.Any(id=>id<0) ||
            rows.Any(row=>row.GetType()!=typeof(CopiedRow) || !PlainDisplayRoot(row)))
            throw new SqlWriteDependencyException("Для первой вставки Excel не подтверждены обычные позиции и ключи справочника.");
        return new(nonce,empty with {Members=null},operation,owner,
            batch:rows.Select((r,i)=>new ClipboardRoot(r with {Children=null},catalog[i])).ToArray());
    }

    internal static bool SupportsFirstClipboardFamilies(Original empty,IReadOnlyList<CopiedRow> roots) =>
        roots.Any(r=>r.Children is {Count:>0}) && SupportsFirstClipboardShape(empty,roots);

    internal static SqlRootPositionInsertCommand CreateOwnedFirstClipboardFamilies(string nonce,Original empty,IReadOnlyList<CopiedRow> roots,
        IReadOnlyList<long> catalog,Guid operation,Guid owner)
    {
        if (!SupportsFirstClipboardFamilies(empty,roots) || catalog.Count!=roots.Sum(r=>1+(r.Children?.Count??0)) || catalog.Any(id=>id<=0))
            throw new SqlWriteDependencyException("Для первого раздела не подтверждены комплектующие или их номенклатура.");
        return new(nonce,empty with {Members=null},operation,owner,batch:FreezeClipboardGraph(roots,catalog));
    }

    // Register keys from the exact frozen internal source, never a flattened
    // header/child or incomplete family. A single formula leaf may have the
    // native four-cell witness instead of a complete family publication.
    internal static bool SupportsFirstReviewedCatalogKeys(string nonce,Original empty,IReadOnlyList<CopiedRow> roots) =>
        SupportsFirstClipboardShape(empty,roots) &&
        (roots is [FirstFormulaCopy {Origin:null} leaf] && leaf.Nonce==nonce && leaf.Children is not {Count:>0} ||
         ProvenComponentFormulaFamilies(roots,nonce,empty.Identity.ProtocolEpoch,firstSection:true));

    internal static SqlRootPositionInsertCommand CreateOwnedFirstReviewedClipboard(string nonce,Original empty,
        IReadOnlyList<CopiedRow> roots,IReadOnlyList<long> catalog,Guid operation,Guid owner)
    {
        if(!SupportsFirstReviewedCatalogKeys(nonce,empty,roots) ||
            catalog.Count!=roots.Sum(r=>1+(r.Children?.Count??0)) || catalog.Any(id=>id<0) || !catalog.Contains(0))
            throw new SqlWriteDependencyException("Для новых ключей справочника не подтверждены полные исходные строки.");
        return new(nonce,empty with {Members=null},operation,owner,batch:FreezeClipboardGraph(roots,catalog));
    }

    private bool ValidFirstClipboardBatch()
    {
        if (batch is null || batch.Any(r=>r.CatalogId<0 || r.Row is FirstFormulaCopy f && f.Nonce!=FixtureNonce)) return false;
        var roots=batch.Where(r=>r.ParentOrdinal is null).Select(r=>r.Row).ToArray();
        return SupportsFirstClipboardShape(original,roots) &&
            (!AddsExcelCatalogKeys || batch.All(r=>r.ParentOrdinal is null && r.Row.GetType()==typeof(CopiedRow) &&
                r.Row.Children is not {Count:>0} && PlainDisplayRoot(r.Row)) ||
                SupportsFirstReviewedCatalogKeys(FixtureNonce,original,roots)) &&
            FlattenClipboardFamilies(roots).SequenceEqual(batch.Select(e=>(e.Row,e.ParentOrdinal)));
    }

    internal static bool SupportsClipboardRoot(Original original, CopiedRow row, long anchor)
    {
        if (!Admitted(original.Identity) || !original.RequiresProtectedIdentity || original.SystemId<=0 ||
            row.Children is { Count:>0 } || SqlServerDatabase.ValidateCopiedRows([row]) is not null) return false;
        var native=Members(original).OrderBy(entry=>entry.Order).ToArray();
        if (native.Length<1 || native.Length>=SqlPositionOrderOriginal.MaxPositions ||
            !native.Any(entry=>entry.Id==anchor && entry.ParentId is null && entry.Outside==false) ||
            native.Where((entry,index)=>entry.Order!=index || entry.StageSource is not null).Any()) return false;
        // With dense native tree order, the existing root shift is exactly the
        // same transformation as the legacy copied-row pack. Do not silently
        // change what Undo restores when the old order has gaps.
        return SqlSectionOrderOriginal.MatchesDisplayedTree(native,native.Select(entry=>(entry.Id,entry.ParentId)),
            SqlPositionOrderOriginal.MaxPositions,minEntries:1);
    }

    internal static SqlRootPositionInsertCommand CreateOwnedClipboardRoot(string nonce, Original original, CopiedRow row,
        long catalogId, long anchor, Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce,"N",out _) || catalogId<=0 || !SupportsClipboardRoot(original,row,anchor))
            throw new SqlWriteDependencyException("В S-01 доступна одна обычная строка с неизменным порядком и действующей номенклатурой.");
        return new(nonce,original with { Members=Array.AsReadOnly(Members(original).ToArray()) },operation,session,
            afterId:anchor,clipboard:new(row with { Children=null },catalogId));
    }

    internal static Task<long> CaptureClipboardCatalogAsync(string cs,string nonce,CopiedRow row,SqlWriteFeedCursor displayed) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,token)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token,displayed:displayed);
            if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed) || !checkpoint.EnabledKinds.Contains(FixtureKind))
                throw new SqlWriteDependencyException("Допуск вставки или снимок КП изменился.");
            return ReadClipboardCatalog(conn,tx,row,lockKey:false,token);
        },CancellationToken.None);

    private static long ReadClipboardCatalog(SqlConnection conn,SqlTransaction tx,CopiedRow row,bool lockKey,CancellationToken token=default)
    {
        using var cmd=new SqlCommand("SELECT TOP(2) id FROM dbo.catalog_items " +
            (lockKey ? "WITH (UPDLOCK,HOLDLOCK) " : "") + "WHERE [key]=@copyKey ORDER BY id",conn,tx);
        cmd.Parameters.Add("@copyKey",SqlDbType.NVarChar,600).Value=SqlCatalogCopiedRow.KeyOf(row);
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if (!reader.Read()) throw new SqlWriteDependencyException("Для этой строки нет существующей позиции в справочнике. Вставка отменена.");
        var id=SqlInteger.ReadInt64(reader,0);
        if (id<=0 || reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Позиция справочника неоднозначна. Вставка отменена.");
        return id;
    }

    private (long PositionId,long SystemId,int Order,string? Error) ApplyClipboardRoot(SqlConnection conn,
        SqlTransaction tx,SqlWriteIntent intent,ClipboardRoot copy)
    {
        // Use the same typed order CAS as the inverse, and then the original
        // copied-row SQL, including nullable prices, notes and formulas.
        ApplyExactOrders(conn,tx,intent);
        if (ReadClipboardCatalog(conn,tx,copy.Row,lockKey:true)!=copy.CatalogId)
            throw new SqlWriteDependencyException("Связь со справочником изменилась. Вставка отменена.");
        var id=SqlServerDatabase.InsertCopiedRootInScopedTransaction(conn,tx,original.Identity.ContractId,
            original.Identity.ObjectId,original.SystemId,insertionOrder,copy.Row,intent.OperationId);
        return (id,original.SystemId,insertionOrder,null);
    }

    private IEnumerable<ClipboardRoot> Copies => batch ?? (clipboard is null ? [] : [clipboard]);
    private IEnumerable<SqlWriteScopeRequest> ClipboardScopes() => Copies.Select(c=>c.CatalogId).Where(id=>id>0).Distinct().SelectMany(id=>
        new SqlWriteScopeRequest[] { new(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared) });

    private IEnumerable<SqlWriteExpectation> ClipboardDependencies()
    {
        var ordinal=0;
        // Only the new non-first multi-formula shape carries origin ordinals. Keep all older
        // request bytes unchanged. The origin is frozen evidence, not a row to update/lock.
        bool origins=original.SystemId>0 && batch is {Length:>1} && batch[0].Row is FirstFormulaCopy {Origin:not null} &&
            batch.Skip(1).Any(r=>r.ParentOrdinal is null && r.Row is FirstFormulaCopy {Origin:not null});
        SourceFamily? donor=null;
        int local=0;
        SourceFamily? linked=null; int linkedOrdinal=0;
        foreach (var (row,id,parentOrdinal) in Copies)
        {
            var suffix=batch is null ? "" : "_" + (ordinal++).ToString(System.Globalization.CultureInfo.InvariantCulture);
            SqlWriteExpectation Value(string field,object? value) =>
                new(new(id==0 ? (original.SystemId==0 ? SqlWriteEntity.Contract : SqlWriteEntity.System) : SqlWriteEntity.CatalogItem,
                    id==0 ? (original.SystemId==0 ? original.Identity.ContractId : original.SystemId) : id,field+suffix),SqlWriteValue.From(value));
            if(parentOrdinal is int parent) yield return Value("clipboard_parent_ordinal",parent);
            if(origins)
            {
                if(parentOrdinal is null)
                {
                    donor=((FirstFormulaCopy)row).Origin!; local=0;
                    yield return Value("clipboard_origin_contract",donor.Contract);
                    yield return Value("clipboard_origin_system",donor.System);
                    yield return Value("clipboard_origin_ordinal",donor.At);
                }
                yield return Value("clipboard_origin_position",donor!.Ids[local++]);
            }
            if(row is FirstFormulaCopy {Origin:{PartialParent:>0} part})
            {
                yield return Value("clipboard_partial_contract",part.Contract);
                yield return Value("clipboard_partial_system",part.System);
                yield return Value("clipboard_partial_parent",part.PartialParent);
                yield return Value("clipboard_partial_child",part.Ids[0]);
            }
            if(parentOrdinal is null) { linked=(row as FirstFormulaCopy)?.Origin; linkedOrdinal=0; }
            if(linked is {LinkedFull:long full,LinkedSources:{ } sourceIds})
            {
                yield return Value("clipboard_linked_stage",linked.Contract);
                yield return Value("clipboard_linked_full",full);
                yield return Value("clipboard_linked_position",linked.Ids[linkedOrdinal]);
                yield return Value("clipboard_linked_source",sourceIds[linkedOrdinal++]);
            }
            yield return Value("clipboard_key",Catalog.Key(row.Name,row.Unit));
            yield return Value("clipboard_name",row.Name);
            yield return Value("clipboard_unit",row.Unit);
            yield return Value("clipboard_qty",(double)row.Qty);
            yield return Value("clipboard_price",(double)row.Price);
            yield return Value("clipboard_purchase",(double?)row.PurchasePrice);
            yield return Value("clipboard_note",row.Note);
            yield return Value("clipboard_formulas",row.Formulas);
            yield return Value("clipboard_work_price",(double?)row.WorkPrice);
        }
    }

    // Check the exact old copy DML's native cells without retaining temporary
    // tables after commit. This proof also runs for late ACK and before Undo.
    private const string ClipboardPositionMatchesSql = """
        p.parent_id IS NULL AND p.stage_src IS NULL AND p.source_row IS NULL
        AND p.[order]=@order AND p.out_of_kp=0 AND p.catalog_item_id=@copyCatalog
        AND EXISTS(SELECT 1 FROM dbo.catalog_items ci WHERE ci.id=@copyCatalog AND ci.[key]=@copyKey)
        AND NOT EXISTS(SELECT CONVERT(binary(8),p.qty),CONVERT(binary(8),p.price),
          CONVERT(binary(8),p.purchase_price),CONVERT(binary(8),p.work_price),
          DATALENGTH(p.name),CONVERT(varbinary(max),p.name),DATALENGTH(p.unit),CONVERT(varbinary(max),p.unit),
          DATALENGTH(p.note),CONVERT(varbinary(max),p.note),DATALENGTH(p.formulas),CONVERT(varbinary(max),p.formulas)
          EXCEPT SELECT CONVERT(binary(8),@copyQty),CONVERT(binary(8),@copyPrice),
          CONVERT(binary(8),@copyPurchase),CONVERT(binary(8),@copyWork),
          DATALENGTH(@copyName),CONVERT(varbinary(max),@copyName),DATALENGTH(@copyUnit),CONVERT(varbinary(max),@copyUnit),
          DATALENGTH(@copyNote),CONVERT(varbinary(max),@copyNote),DATALENGTH(@copyFormulas),CONVERT(varbinary(max),@copyFormulas))
        AND NOT EXISTS(SELECT 1 FROM dbo.positions linked WHERE linked.parent_id=p.id OR linked.stage_src=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.procurement q WHERE q.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s WHERE s.position_id=p.id)
        AND
        """ + " " + SqlServerDatabase.PlainInsertedPositionDefaultsSql;

    private static void BindClipboardRoot(SqlCommand cmd,ClipboardRoot source)
    {
        var row=source.Row;
        cmd.Parameters.Add("@copyCatalog",SqlDbType.BigInt).Value=source.CatalogId;
        cmd.Parameters.Add("@copyKey",SqlDbType.NVarChar,600).Value=SqlCatalogCopiedRow.KeyOf(row);
        cmd.Parameters.Add("@copyQty",SqlDbType.Float).Value=(double)row.Qty;
        cmd.Parameters.Add("@copyPrice",SqlDbType.Float).Value=SqlCatalogCopiedRow.PriceOf(row);
        cmd.Parameters.Add("@copyPurchase",SqlDbType.Float).Value=(object?)SqlCatalogCopiedRow.PurchaseOf(row)??DBNull.Value;
        cmd.Parameters.Add("@copyWork",SqlDbType.Float).Value=(object?)(double?)row.WorkPrice??DBNull.Value;
        cmd.Parameters.Add("@copyName",SqlDbType.NVarChar,-1).Value=row.Name;
        cmd.Parameters.Add("@copyUnit",SqlDbType.NVarChar,32).Value=row.Unit;
        cmd.Parameters.Add("@copyNote",SqlDbType.NVarChar,-1).Value=row.Note;
        cmd.Parameters.Add("@copyFormulas",SqlDbType.NVarChar,-1).Value=row.Formulas;
    }
}
