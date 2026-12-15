using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Frozen inputs of a supplier Excel request, separate from the
/// editable print copy. Marking SQL must never silently use a newer quantity,
/// supplier or movement status than the one the user reviewed.</summary>
internal sealed record SqlSupplierRequestProof(
    long PositionId, long ProcurementId, long SystemId, string SystemName,
    string Name, string Unit, string Supplier, string Source, string Note,
    SqlSupplierRequestProof.NativeValues Native)
{
    internal sealed record NativeValues(SqlWriteValue Qty, SqlWriteValue Received,
        SqlWriteValue Issued, long? SupplierId, SqlWriteValue Cost);

    internal static SqlSupplierRequestProof Capture(SqlServerProcurement.BuyRow row)
    {
        if (row.PositionId<=0 || row.SystemId<=0 || row.ProcurementId is not >0 ||
            row.RequestValues is not { SupplierId: >0 } native ||
            native.Qty.Value is not double || row.Qty<=0 || row.Work ||
            row.OutOfKp || row.ParentPositionId is not null || string.IsNullOrWhiteSpace(row.Supplier))
            throw new SqlWriteDependencyException("Для отметки заявки нужны точные исходные строки закупки.");
        return new(row.PositionId,row.ProcurementId.Value,row.SystemId,row.SystemName,
            row.Name,row.Unit,row.Supplier,row.Source,row.Note,native);
    }

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        SqlWriteExpectation Expected(SqlWriteEntity entity,long id,string field,SqlWriteValue value) =>
            new(new(entity,id,field),value);
        yield return Expected(SqlWriteEntity.Position,PositionId,"qty",Native.Qty);
        yield return Expected(SqlWriteEntity.Position,PositionId,"request_received",Native.Received);
        yield return Expected(SqlWriteEntity.Position,PositionId,"request_issued",Native.Issued);
        yield return Expected(SqlWriteEntity.System,SystemId,"name",SqlWriteValue.From(SystemName));
        yield return Expected(SqlWriteEntity.Procurement,ProcurementId,"supplier_id",SqlWriteValue.From(Native.SupplierId));
        yield return Expected(SqlWriteEntity.Procurement,ProcurementId,"source",SqlWriteValue.From(Source));
        yield return Expected(SqlWriteEntity.Procurement,ProcurementId,"cost_price",Native.Cost);
        yield return Expected(SqlWriteEntity.Procurement,ProcurementId,"note",SqlWriteValue.From(Note));
    }

    private static readonly int[] RequestTextOrdinals = [1,2,3,9,10,11,14,15,17,18,22,24,26];

    // The existing bounded purchase projection computes the same movement
    // quantities as the dialog. HOLDLOCK is limited to the requested IDs and
    // holds its reads until the outer write transaction ends.
    internal static void RequireCurrent(SqlConnection conn,SqlTransaction tx,int contractId,
        IReadOnlyList<SqlSupplierRequestProof> originals)
    {
        if(originals.Count is <1 or >SqlProcurementFieldCommand.MaxOwnedPositions)
            throw new ArgumentException("Exact bounded supplier request required.");
        // All application locks were acquired before validation. HOLDLOCK
        // retains the physical evidence of every batch through the same tx.
        var budget = new SqlFeedProjectionBudget();
        var day = DateTime.Today;
        foreach (var batch in originals.OrderBy(o => o.PositionId).Chunk(SqlServerProcurement.MaxIncrementalBuyRows))
            RequireBatch(conn, tx, contractId, batch, budget, day);
    }

    private static void RequireBatch(SqlConnection conn,SqlTransaction tx,int contractId,
        IReadOnlyList<SqlSupplierRequestProof> originals, SqlFeedProjectionBudget budget, DateTime day)
    {
        using var cmd=new SqlCommand(SqlServerProcurement.BuyRowsQuery(originals.Count,
            includeProcurementIdentity:true,includeRequestEvidence:true,holdRequestLocks:true),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        for(var i=0;i<originals.Count;i++)
            cmd.Parameters.Add("@pos"+i,SqlDbType.BigInt).Value=originals[i].PositionId;
        using var reader=cmd.ExecuteReader();
        var rows = new List<SqlSupplierRequestProof>(originals.Count);
        while (reader.Read())
        {
            if (rows.Count == originals.Count || reader.FieldCount != 31)
                throw new SqlWriteDependencyException("Изменился исходный состав заявки.");
            // Bound every text field consumed by MapBuyRow, including values
            // not retained in the final proof. The budget spans all chunks.
            foreach (var ordinal in RequestTextOrdinals) budget.Charge(reader, ordinal);
            rows.Add(Capture(SqlServerProcurement.MapBuyRow(reader, day)));
        }
        var actual=rows.OrderBy(row=>row.PositionId);
        if(!originals.OrderBy(row=>row.PositionId).SequenceEqual(actual) || reader.NextResult())
            throw new SqlWriteDependencyException("Количество, поставщик, состав или исходные данные заявки изменились. Excel сохранён без отметки.");
    }
}
