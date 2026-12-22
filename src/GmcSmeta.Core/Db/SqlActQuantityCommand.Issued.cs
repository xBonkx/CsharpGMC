using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlActQuantityCommand
{
    private readonly IssuedSource? issued;
    internal sealed record IssuedMovement(long Position,long Id,string Kind,long? QuantityBits);

    // Selected IDs include rows with no movements and rows whose calculated volume is unchanged.
    // The fingerprint must distinguish e.g. a deleted issue replaced by an equal new issue.
    private sealed record IssuedSource(long[] Selected,decimal[] Totals,string Digest)
    {
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx,long contract)
        {
            var current=ReadMovements(conn,tx,contract,Selected,locked:true,default);
            if(Digest!=IssuedDigest(Selected,current.Rows) ||
                !Selected.Select(id=>current.Totals.GetValueOrDefault(id)).SequenceEqual(Totals))
                throw new SqlWriteDependencyException("Изменилась выдача или возврат по выбранным позициям. Обновите КС-2.");
        }
    }

    internal static string IssuedDigest(long[] selected,IReadOnlyList<IssuedMovement> rows)=>
        SqlActSignatureCommand.Digest(new { Selected=selected,Movements=rows });

    // Capture native source rows on demand, without slowing down every opening of a КС.
    // Compare the SQL aggregate actually used by the legacy sheet with the displayed one.
    // The original graph (including peers and formulas) is still the displayed graph, never a recapture.
    internal static async Task<SqlActQuantityCommand?> PrepareIssuedAsync(string cs,string nonce,Original graph,
        IReadOnlyDictionary<long,decimal> displayed,SqlWriteFeedCursor observed,Guid session,CancellationToken token=default,
        Func<IReadOnlyList<(long PositionId,decimal Qty)>,bool>? present=null)
    {
        var ids=Selection(displayed.Keys.Order(),true);
        var expected=ids.ToDictionary(id=>id,id=>displayed[id]);
        var edits=await Task.Run(()=>IssuedEdits(graph,expected,ids),token);
        if(present is not null && !present(edits.AsReadOnly())) return null;
        return await SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            if(!SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct).IsCompletedContinuationOf(observed))
                throw new SqlWriteDependencyException("История КС изменилась. Обновите её перед заполнением.");
            var native=ReadMovements(conn,tx,graph.Header.Identity.ContractId,ids,locked:false,ct);
            if(ids.Any(id=>native.Totals.GetValueOrDefault(id)!=expected[id]))
                throw new SqlWriteDependencyException("Отображённая выдача изменилась. Обновите КС-2.");
            return MakeIssuedCommand(nonce,graph,expected,native.Rows,session,ids,edits);
        },token);
    }

    internal static SqlActQuantityCommand? MakeIssuedCommand(string nonce,Original graph,
        IReadOnlyDictionary<long,decimal> issuedTotals,IReadOnlyList<IssuedMovement> movements,Guid session)
    {
        var ids=Selection(issuedTotals.Keys.Order(),true);
        return MakeIssuedCommand(nonce,graph,issuedTotals,movements,session,ids,IssuedEdits(graph,issuedTotals,ids));
    }

    private static SqlActQuantityCommand? MakeIssuedCommand(string nonce,Original graph,
        IReadOnlyDictionary<long,decimal> issuedTotals,IReadOnlyList<IssuedMovement> movements,Guid session,
        long[] ids,List<(long PositionId,decimal Qty)> edits)
    {
        if(movements.Count>SqlFeedSnapshot.MaxLargeRows || movements.Any(m=>m.Id<=0 || !issuedTotals.ContainsKey(m.Position)) ||
            movements.Select(m=>m.Id).Distinct().Count()!=movements.Count)
            throw new SqlWriteDependencyException("Недостоверный состав выдачи по выбранным позициям.");
        if(edits.Count==0) return null;
        var quantities=CreateFormulaOwnedSchema32(nonce,graph,Guid.NewGuid(),session,
            edits.Select(e=>new SqlServerActs.ActQuantityEdit(e.PositionId,e.Qty,"",false)).ToArray(),Guid.NewGuid());
        if(quantities.IsStructural)
            throw new SqlWriteDependencyException("Заполнение удаляет связанную доппозицию без точной отмены. Ничего не записано.");
        var basis=new IssuedSource(ids,ids.Select(id=>issuedTotals[id]).ToArray(),IssuedDigest(ids,movements));
        var witness=new SqlWriteExpectation(new(SqlWriteEntity.Act,graph.Header.ActId,"issued_source"),SqlWriteValue.From(
            SqlActSignatureCommand.Digest(new { basis.Digest,basis.Totals })));
        var intent=quantities.Intent;
        return new(nonce,quantities.original,new(intent.OperationId,session,FixtureKind,intent.Changes,
            intent.Expectations.Append(witness),intent.AtomicGroupId,intent.ProtocolEpoch),issued:basis);
    }

    // The preview and writer use the same historical balance, not the strings in the grid.
    private static List<(long PositionId,decimal Qty)> IssuedEdits(Original graph,
        IReadOnlyDictionary<long,decimal> issuedTotals,long[] ids)
    {
        if(!graph.FullFormulaScope) throw new SqlWriteDependencyException("Нет полного снимка объёмов КС-2.");
        var membership=graph.Rows.ToDictionary(row=>row.PositionId);
        var closed=graph.ClosedTotals();
        var states=ids.Select(id=>
        {
            if(!membership.TryGetValue(id,out var row) || row.Formula.Contains('@'))
                throw new SqlWriteDependencyException("Выбор позиций акта изменился.");
            return new KsBatchPosition(id,Amount(row.Limit),closed.GetValueOrDefault(id),
                Amount(row.Quantity),Amount(row.Price),false,false);
        }).ToArray();
        return KsBatchQuantities.FillIssued(states,issuedTotals);
    }

    private static (List<IssuedMovement> Rows,Dictionary<long,decimal> Totals) ReadMovements(
        SqlConnection conn,SqlTransaction tx,long contract,long[] ids,bool locked,CancellationToken token)
    {
        var rows=new List<IssuedMovement>();
        var totals=new Dictionary<long,decimal>();
        using var index=new SqlCommand(SqlServerProcurement.IndependentMovementIndexSql,conn,tx);
        if(SqlReadCancellation.Scalar(index,token) is not string {Length:>0 and <=128} name)
            throw new SqlWriteDependencyException("Нет проверенного индекса движений по позиции. Ничего не записано.");
        using var identifiers=new SqlCommandBuilder();
        var indexId=identifiers.QuoteIdentifier(name);
        var examined=0;
        foreach(var part in ids.Chunk(256))
        {
            using var cmd=new SqlCommand {Connection=conn,Transaction=tx};
            var names=part.Select((id,i)=>
            {
                var parameter="@p"+i;
                cmd.Parameters.Add(parameter,SqlDbType.BigInt).Value=id;
                return "("+parameter+")";
            }).ToArray();
            cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contract;
            cmd.Parameters.Add("@cap",SqlDbType.Int).Value=SqlFeedSnapshot.MaxLargeRows-examined+1;
            // Seek each selected range, including the empty end of it. Limit ALL kinds before any
            // sort/window/filter on movements. Never scan a large contract to prove a small selection.
            cmd.CommandText=$"""
                DECLARE @picked TABLE(pos bigint,id bigint,kind nvarchar(32),direction int,qty float);
                INSERT @picked
                SELECT TOP (@cap) m.position_id,m.id,CASE WHEN DATALENGTH(m.kind)<=64 THEN LEFT(m.kind,32) END,
                    CASE WHEN m.kind=N'out' THEN 1 WHEN m.kind=N'back' THEN -1 ELSE 0 END,m.qty
                FROM (VALUES {string.Join(",",names)}) chosen(id)
                JOIN dbo.positions p ON p.id=chosen.id
                JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.movements AS m WITH ({(locked?"HOLDLOCK,":"")}FORCESEEK ({indexId} (position_id))) ON m.position_id=p.id
                WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0
                OPTION (FORCE ORDER,LOOP JOIN);
                IF @@ROWCOUNT>=@cap THROW 51000,N'Слишком много движений для одной точной сверки. Ничего не записано.',1;
                SELECT pos,id,kind,direction,qty,
                    SUM(CASE direction WHEN 1 THEN qty WHEN -1 THEN -qty ELSE 0 END) OVER(PARTITION BY pos)
                FROM @picked ORDER BY pos,id;
                """;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var r=SqlReadCancellation.ExecuteReader(cmd,token);
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();
                examined++;
                if(r.GetInt32(3)==0) continue;
                if(r.IsDBNull(2)) throw new SqlWriteDependencyException("Неподдерживаемый тип движения.");
                var position=SqlInteger.ReadInt64(r,0);
                rows.Add(new(position,SqlInteger.ReadInt64(r,1),r.GetString(2),
                    r.IsDBNull(4)?null:BitConverter.DoubleToInt64Bits(r.GetDouble(4))));
                totals[position]=r.IsDBNull(5)?0m:Money.FromDouble(r.GetDouble(5));
            }
        }
        return(rows,totals);
    }
}
