using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact ordinary KS-2 logical line membership and quantity,
/// including insertion/deletion without formulas or calculated SMR effects.
/// Uses the ordinary batch mutation/audit and common protocol/inverse.
/// The logical line key is (act,position), not the disposable identity of
/// a row in act_lines. Only the reviewed leaf schema without inbound FKs
/// and exactly reproducible line prices admits this route.</summary>
internal sealed class SqlActQuantityCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_act_quantity";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal sealed record Row(long ActId, long PositionId, long SystemId,
        SqlWriteValue Quantity, SqlWriteValue Limit, SqlWriteValue Price, SqlWriteValue WorkPrice)
    {
        // NULL means absent, not a persisted zero-quantity row. Prices are
        // separate exact dependencies, also when the line does not exist.
        internal SqlWriteTarget Target => LogicalQuantity(ActId,PositionId);
    }

    private static SqlWriteTarget LogicalQuantity(long actId,long positionId) =>
        new(SqlWriteEntity.Act,actId,"position_"+positionId.ToString(System.Globalization.CultureInfo.InvariantCulture)+"_qty");
    private static decimal Amount(SqlWriteValue value) =>
        value.Value is double number ? Money.FromDouble(number) : 0m;

    // Other acts' existing lines participate in the ordinary remaining-KP
    // calculation, irrespective of signature. Retain their exact identity
    // and native quantity, not merely a potentially equal rounded sum.
    private const int MaxOtherLines = 200; // bounded field-lock parameter budget
    internal sealed record OtherLine(long LineId, long ActId, long PositionId, SqlWriteValue Quantity);
    internal sealed record Original(SqlActChargeOriginal Header, Row[] Rows, OtherLine[] OtherLines)
    {
        internal decimal ClosedElsewhere(long positionId) => OtherLines
            .Where(line => line.PositionId == positionId)
            .Sum(line => Money.FromDouble((double)line.Quantity.Value!));
    }
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;

    private SqlActQuantityCommand(string nonce, Original original, SqlWriteIntent intent)
    {
        FixtureNonce = nonce; this.original = original; Intent = intent;
        scope = new(SqlActChargeCommand.SharedScopeRequests(original.Header)
            .Concat(original.Rows.SelectMany(row => new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.System,row.SystemId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)
            }))
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    private static long[] Selection(IEnumerable<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var selected = ids.Take(SqlServerActs.QuantityWriteBatchLimit + 1).ToArray();
        if (selected.Length is < 1 or > SqlServerActs.QuantityWriteBatchLimit ||
            selected.Any(id => id <= 0) || selected.Distinct().Count() != selected.Length)
            throw new ArgumentException("Exact bounded KS quantity selection required.", nameof(ids));
        return selected;
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce,
        long contractId, long actId, IEnumerable<long> positionIds, CancellationToken token = default)
    {
        var selected = Selection(positionIds);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
            (conn, tx, ct) => Read(conn, tx, contractId, actId, selected, ct), token);
    }

    internal static Original Read(SqlConnection conn, SqlTransaction tx, long contractId, long actId,
        long[] ids, CancellationToken token = default)
    {
        // Reuse the complete legal identity, archive, signed, membership,
        // explicit KS-3 override exclusions of the charge writer. Other acts
        // are read below as exact remaining-quantity dependencies.
        ids=Selection(ids);
        var header = SqlActChargeOriginal.Read(conn, tx, contractId, actId, SqlActChargeField.Pnr, token);
        if (header.Identity.SmrMode != "sum")
            throw new SqlWriteDependencyException("Quantity candidate requires independent sum-mode SMR.");
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        cmd.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
        cmd.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
        var names = ids.Select((id,i) =>
        {
            var name = "@pos" + i;
            cmd.Parameters.Add(name, SqlDbType.BigInt).Value = id;
            return name;
        }).ToArray();
        cmd.CommandText = """
            SELECT al.id,p.id,p.system_id,al.qty,p.qty,p.price,ISNULL(p.work_price,0),
                   al.price,al.work_price
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            LEFT JOIN dbo.act_lines al ON al.position_id=p.id AND al.act_id=@act
            WHERE sy.contract_id=@cid AND p.parent_id IS NULL
              AND p.out_of_kp=0 AND p.stage_src IS NULL
              AND (al.id IS NULL OR DATALENGTH(al.qty_formula)=0)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines f WHERE f.act_id=@act
                AND (f.qty_formula IS NULL OR DATALENGTH(f.qty_formula)<>0))
              AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.act_lines'))
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.act_lines'))=7
              AND p.id IN (
            """ + string.Join(",",names) + ") ORDER BY al.position_id; " +
            "SELECT TOP (" + (MaxOtherLines + 1) + ") al.id,al.act_id,al.position_id,al.qty " +
            "FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id " +
            "WHERE a.contract_id=@cid AND a.id<>@act AND al.position_id IN (" +
            string.Join(",",names) + ") ORDER BY al.id;";
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<Row>(ids.Length);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (Enumerable.Range(4,3).Any(reader.IsDBNull))
                throw new SqlWriteDependencyException("Exact native position evidence unavailable.");
            var limit=Native(4);
            var price=Native(5);
            var work=Native(6);
            if(Amount(limit)<0 || !Reversible(price) || !Reversible(work))
                throw new SqlWriteDependencyException("Position prices cannot be restored exactly.");
            var quantity=SqlWriteValue.From(null);
            if(!reader.IsDBNull(0))
            {
                if(reader.IsDBNull(3)||reader.IsDBNull(7)||reader.IsDBNull(8))
                    throw new SqlWriteDependencyException("Exact native line evidence unavailable.");
                quantity=Native(3);
                if(Amount(quantity)<=0.000001m || !Reversible(quantity) ||
                    !Native(7).Equals(price) || !Native(8).Equals(work))
                    throw new SqlWriteDependencyException("Existing line is not exactly reproducible at position prices.");
            }
            rows.Add(new(actId,SqlInteger.ReadInt64(reader,1),SqlInteger.ReadInt64(reader,2),
                quantity,limit,price,work));

            SqlWriteValue Native(int index)
            {
                var value=reader.GetDouble(index);
                if(!double.IsFinite(value)||Math.Abs(value)>1_000_000_000_000d)
                    throw new SqlWriteDependencyException("Native quantity or price outside reviewed bounds.");
                return SqlWriteValue.From(value);
            }
            static bool Reversible(SqlWriteValue value)=>
                SqlWriteValue.From((double)Amount(value)).Equals(value);
        }
        if(rows.Count!=ids.Length || !rows.Select(row=>row.PositionId).ToHashSet().SetEquals(ids) || !reader.NextResult())
            throw new SqlWriteDependencyException("Exact existing line selection unavailable.");
        var otherLines=new List<OtherLine>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(otherLines.Count==MaxOtherLines || reader.IsDBNull(3))
                throw new SqlWriteDependencyException("Other-act quantity evidence exceeds the reviewed budget or is incomplete.");
            var amount=reader.GetDouble(3);
            if(!double.IsFinite(amount) || amount<0 || amount>1_000_000_000_000d)
                throw new SqlWriteDependencyException("Other-act native quantity is not reversible.");
            otherLines.Add(new(SqlInteger.ReadInt64(reader,0),SqlInteger.ReadInt64(reader,1),
                SqlInteger.ReadInt64(reader,2),SqlWriteValue.From(amount)));
        }
        if(reader.NextResult() || otherLines.Select(line=>(line.ActId,line.PositionId)).Distinct().Count()!=otherLines.Count)
            throw new SqlWriteDependencyException("Ambiguous other-act line membership.");
        var original=new Original(header,rows.ToArray(),otherLines.ToArray());
        if(rows.Any(row=>ActQuantityPolicy.ExceedsKp(Amount(row.Quantity),
            Amount(row.Limit),original.ClosedElsewhere(row.PositionId),0m)))
            throw new SqlWriteDependencyException("Existing quantity is above the remaining KP balance.");
        token.ThrowIfCancellationRequested();
        return original;
    }

    private static IEnumerable<SqlWriteExpectation> Dependencies(Original original)
    {
        foreach(var dependency in original.Header.Dependencies()) yield return dependency;
        foreach(var row in original.Rows)
        {
            yield return new(new(SqlWriteEntity.Position,row.PositionId,"system_id"),SqlWriteValue.From(row.SystemId));
            yield return new(new(SqlWriteEntity.Position,row.PositionId,"qty"),row.Limit);
            yield return new(new(SqlWriteEntity.Position,row.PositionId,"price"),row.Price);
            yield return new(new(SqlWriteEntity.Position,row.PositionId,"work_price"),row.WorkPrice);
        }
        foreach(var line in original.OtherLines)
        {
            yield return new(new(SqlWriteEntity.ActLine,line.LineId,"act_id"),SqlWriteValue.From(line.ActId));
            yield return new(new(SqlWriteEntity.ActLine,line.LineId,"position_id"),SqlWriteValue.From(line.PositionId));
            yield return new(LogicalQuantity(line.ActId,line.PositionId),line.Quantity);
        }
    }

    internal static SqlActQuantityCommand CreateOwnedSchema32(string nonce, Original captured,
        Guid operation, Guid session, IReadOnlyDictionary<long,decimal> inputs, Guid? atomicGroup = null)
    {
        ArgumentNullException.ThrowIfNull(captured);
        ArgumentNullException.ThrowIfNull(inputs);
        if(!Guid.TryParseExact(nonce,"N",out _)) throw new InvalidOperationException("Exact owned fixture nonce required.");
        var ids = Selection(captured.Rows.Select(row=>row.PositionId));
        if(inputs.Count!=ids.Length || ids.Any(id=>!inputs.ContainsKey(id)) ||
            (ids.Length>1 && atomicGroup is null))
            throw new ArgumentException("Exact selected quantity inputs and group identity required.",nameof(inputs));
        // Freeze the original array; no caller mutation after submission.
        var original = new Original(captured.Header,captured.Rows.ToArray(),captured.OtherLines.ToArray());
        var changes = original.Rows.Select(row=>
        {
            var qty=inputs[row.PositionId];
            if(qty<0m || qty>1_000_000_000_000m ||
                Money.FromDouble((double)qty)!=qty ||
                ActQuantityPolicy.ExceedsKp(qty,Amount(row.Limit),
                    original.ClosedElsewhere(row.PositionId),0m))
                throw new ArgumentOutOfRangeException(nameof(inputs),"Only exact ordinary quantities within KP balance are admitted.");
            return new SqlWriteChange(row.Target,row.Quantity,
                SqlWriteValue.From(qty<=0.000001m ? null : (object)(double)qty));
        }).ToArray();
        return new(nonce,original,new(operation,session,FixtureKind,changes,
            Dependencies(original),atomicGroup,original.Header.Identity.Epoch));
    }

    internal SqlActQuantityCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        var next=original with { Rows=original.Rows.Select(row=>row with
        { Quantity=receipt.Changes.Single(c=>c.Target==row.Target).After }).ToArray() };
        return new(FixtureNonce,next,SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact quantity intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var header=original.Header;
        var ids=original.Rows.Select(row=>row.PositionId).ToArray();
        var current=Read(conn,tx,header.Identity.ContractId,header.ActId,ids);
        if(current.Header.Identity!=header.Identity || !current.OtherLines.SequenceEqual(original.OtherLines))
            throw new SqlWriteDependencyException("Act legal identity or other-act remaining quantity changed.");
        var desired=new List<(long PositionId,decimal Qty)>();
        foreach(var row in current.Rows)
        {
            var before=original.Rows.Single(o=>o.PositionId==row.PositionId);
            if(row with { Quantity=before.Quantity } != before)
                throw new SqlWriteDependencyException("Quantity line membership or dependency changed.");
            var change=intent.Changes.Single(c=>c.Target==row.Target);
            if(!change.Expected.Equals(row.Quantity))
                throw new SqlWriteConflictException(new(change.Target,change.Expected,row.Quantity,change.Desired,Isolated:false));
            if(!change.Expected.Equals(change.Desired))
                desired.Add((row.PositionId,Amount(change.Desired)));
        }
        if(desired.Count==0)
            return new(intent,current.Rows.Select(row=>new SqlWriteAppliedChange(row.Target,row.Quantity,row.Quantity)));

        // No fallback or formula/positional SMR effects. The ordinary batch
        // inserts/deletes/updates the logical line, with exact current physical
        // membership in its DML and the same balance policy. Re-read all logical
        // rows (including absence) before the journal and commit.
        if(!SqlServerActs.TryApplyPlainQuantityBatch(conn,tx,header.ActId,header.Identity.ContractId,desired,allowSingle:true))
            throw new SqlWriteDependencyException("Ordinary quantity batch no longer eligible.");
        SqlServerActs.LogQuantityBatch(conn,tx,header.ActId,header.Identity.ContractId,desired.Count);
        var after=Read(conn,tx,header.Identity.ContractId,header.ActId,ids);
        if(after.Header.Identity!=header.Identity || !after.OtherLines.SequenceEqual(current.OtherLines) ||
            after.Rows.Any(row=>
            row with { Quantity=current.Rows.Single(o=>o.PositionId==row.PositionId).Quantity } !=
                current.Rows.Single(o=>o.PositionId==row.PositionId)))
            throw new InvalidDataException("Quantity batch changed an unjournaled dependency.");
        return new(intent,after.Rows.Select(row=>new SqlWriteAppliedChange(row.Target,
            current.Rows.Single(o=>o.PositionId==row.PositionId).Quantity,row.Quantity)));
    }
}
