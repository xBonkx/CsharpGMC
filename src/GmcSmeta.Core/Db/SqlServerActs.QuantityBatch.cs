using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerActs
{
    private sealed record PlainQuantityOriginal(long Id, long? LineId, decimal OldQty,
        decimal Limit, string Name, decimal Price, decimal WorkPrice);

    // Called ONLY after act/document/signature/line-scope checks and inside
    // the existing SERIALIZABLE revision transaction or the reviewed scoped
    // quantity command with exact current originals and application locks.
    // False is returned only before ANY business DML. Ordinary callers
    // cannot bypass the no-formula guard. Only the exact scoped full graph
    // caller may supply final formula strings after the shared domain planner.
    // Never use for extras or repeated IDs. An individually confirmed overrun
    // requires the same typed proof and transaction-local native originals.
    internal static bool TryApplyPlainQuantityBatch(SqlConnection conn, SqlTransaction tx,
        long actId, long contractId, IReadOnlyList<(long PositionId, decimal Qty)> changes,
        bool allowSingle = false,IReadOnlyDictionary<long,string>? plannedFormulas=null,
        SqlActQuantityCommand.Original? scopedOriginal=null,
        IReadOnlyDictionary<long,(double? Price,double? Work)>? restoredPrices=null,
        SqlActQuantityCommand? confirmedOverrun=null)
    {
        if (changes.Count < (allowSingle ? 1 : 2)) return false;
        if(confirmedOverrun is not null && (changes is not [var only] || scopedOriginal is null ||
            plannedFormulas is not null || !confirmedOverrun.AllowsBatchOverrun(scopedOriginal,only.PositionId,only.Qty)))
            throw new SqlWriteDependencyException("No exact confirmation for this quantity overrun.");
        if(restoredPrices is {Count:>0} &&
            (scopedOriginal is null || restoredPrices.Any(pair=>
                !scopedOriginal.Rows.Any(row=>row.PositionId==pair.Key && row.Quantity.Value is null) ||
                !changes.Any(change=>change.PositionId==pair.Key && change.Qty>Eps))))
            throw new ArgumentException("Historical prices require exact scoped line restoration.",nameof(restoredPrices));
        // Only the scoped adapter may supply the exact native evidence it just
        // re-read under its position/graph/lifecycle locks in this transaction.
        // Never substitute displayed originals or an unscoped partial balance.
        if(scopedOriginal is not null)
        {
            var selected=scopedOriginal.Rows.Select(row=>row.PositionId).ToHashSet();
            if(!allowSingle || scopedOriginal.Header.ActId!=actId ||
                scopedOriginal.Header.Identity.ContractId!=contractId ||
                scopedOriginal.FullFormulaScope!=(plannedFormulas is not null) ||
                changes.Any(change=>!selected.Contains(change.PositionId)) ||
                scopedOriginal.OtherLines.Any(line=>!selected.Contains(line.PositionId)))
                throw new ArgumentException("Exact current scoped quantity evidence required.",nameof(scopedOriginal));
        }
        if(plannedFormulas is not null && (!allowSingle || plannedFormulas.Count!=changes.Count ||
            changes.Any(change=>!plannedFormulas.TryGetValue(change.PositionId,out var expression) ||
                expression is null || expression.Length>1024 || (change.Qty<=Eps && expression.Length!=0))))
            throw new ArgumentException("Exact final formula plan required.",nameof(plannedFormulas));
        // The scoped reader already proved the exact formula-free act under
        // the shared graph gate; formula writers take the exclusive gate.
        if(plannedFormulas is null && scopedOriginal is null)
        using (var guard = new SqlCommand("""
            SELECT TOP(1) 1 FROM dbo.act_lines
            WHERE act_id=@act AND DATALENGTH(ISNULL(qty_formula,N''))<>0;
            """, conn, tx))
        {
            guard.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
            if (guard.ExecuteScalar() is not null) return false;
        }

        // Prove all requested targets belong to this contract and are ordinary
        // roots before choosing the optimized path. A foreign/missing/extra
        // ID goes back to the original guarded writer, without a partial save.
        var originals = new Dictionary<long, PlainQuantityOriginal>();
        foreach (var chunk in changes.Chunk(500))
        {
            using var read = new SqlCommand { Connection = conn, Transaction = tx };
            read.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
            read.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            var names = new string[chunk.Length];
            for (var index = 0; index < chunk.Length; index++)
            {
                names[index] = "@id" + index.ToString(CultureInfo.InvariantCulture);
                read.Parameters.Add(names[index], SqlDbType.BigInt).Value = chunk[index].PositionId;
            }
            read.CommandText = """
                SELECT p.id,al.id,al.qty,p.qty,ISNULL(p.name,N''),p.price,p.work_price
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                LEFT JOIN dbo.act_lines al ON al.position_id=p.id AND al.act_id=@act
                WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0
                  AND p.id IN (
                """ + string.Join(",", names) + ")";
            using var reader = read.ExecuteReader();
            decimal D(int i) => reader.IsDBNull(i) ? 0m :
                Money.FromDouble(Convert.ToDouble(reader.GetValue(i), CultureInfo.InvariantCulture));
            var count = 0;
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                if (!originals.TryAdd(id, new(id, reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader, 1),
                    D(2), D(3), reader.GetString(4), D(5), D(6))))
                    throw new DBConcurrencyException("Повторяющаяся строка акта.");
                count++;
            }
            if (count != chunk.Length) return false;
        }
        // Keep decimal conversion per closed line, not a SQL FLOAT SUM.
        // Legacy holds the revision transaction. Scoped saves already have
        // all native other-act lines for the selected positions under their
        // exclusive position aggregate locks. Do not scan unrelated positions
        // and accidentally wait on another user's independent act line.
        var closed = scopedOriginal?.ClosedTotals() ?? ClosedByActs(conn, contractId, actId, tx);
        foreach (var (id, qty) in changes)
        {
            var row = originals[id];
            if (ActQuantityPolicy.ExceedsKp(qty, row.Limit, closed.GetValueOrDefault(id), row.OldQty, Eps) &&
                confirmedOverrun is null)
                throw new QuantityOverrunException(
                    $"Сверх КП: доступно {ActQuantityPolicy.Remaining(row.Limit, closed.GetValueOrDefault(id)):0.######}, " +
                    $"требуется {qty:0.######}.\nПозиция: {row.Name}");
        }

        foreach (var chunk in changes.Chunk(250))
        {
            using var write = new SqlCommand { Connection = conn, Transaction = tx };
            write.Parameters.Add("@act", SqlDbType.BigInt).Value = actId;
            write.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            var values = new string[chunk.Length];
            for (var index = 0; index < chunk.Length; index++)
            {
                var (id, qty) = chunk[index];
                var row = originals[id];
                values[index] = $"(@id{index},@line{index},@q{index},@price{index},@work{index},@keep{index},@formula{index})";
                write.Parameters.Add($"@id{index}", SqlDbType.BigInt).Value = id;
                write.Parameters.Add($"@line{index}", SqlDbType.BigInt).Value = (object?)row.LineId ?? DBNull.Value;
                write.Parameters.Add($"@q{index}", SqlDbType.Float).Value = (double)qty;
                var restored=restoredPrices?.GetValueOrDefault(id)??default;
                write.Parameters.Add($"@price{index}", SqlDbType.Float).Value = restored.Price??(double)row.Price;
                write.Parameters.Add($"@work{index}", SqlDbType.Float).Value = restored.Work??(double)row.WorkPrice;
                write.Parameters.Add($"@keep{index}", SqlDbType.Bit).Value = qty > Eps;
                write.Parameters.Add($"@formula{index}",SqlDbType.NVarChar,1024).Value =
                    plannedFormulas is null ? "" : plannedFormulas[id];
            }
            write.CommandText = """
                SET NOCOUNT ON;
                DECLARE @v TABLE(pos bigint PRIMARY KEY,line bigint NULL,qty float,price float,work float,[keep] bit,formula nvarchar(1024));
                INSERT @v(pos,line,qty,price,work,[keep],formula) VALUES
                """ + " " + string.Join(",", values) + ";" + """
                IF NOT EXISTS(SELECT 1 FROM dbo.acts WHERE id=@act AND contract_id=@cid AND signed=0)
                    THROW 51007,'Act scope changed',1;
                IF (SELECT COUNT_BIG(*) FROM @v v JOIN dbo.positions p ON p.id=v.pos
                    JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0)
                    <>(SELECT COUNT_BIG(*) FROM @v)
                    THROW 51007,'Act position scope changed',1;
                IF EXISTS(SELECT 1 FROM @v v LEFT JOIN dbo.act_lines al
                    ON al.act_id=@act AND al.position_id=v.pos
                    WHERE (v.line IS NULL AND al.id IS NOT NULL)
                       OR (v.line IS NOT NULL AND (al.id IS NULL OR al.id<>v.line)))
                    THROW 51007,'Act line identity changed',1;
                DELETE al FROM dbo.act_lines al JOIN @v v ON v.line=al.id AND v.pos=al.position_id
                    WHERE al.act_id=@act AND v.[keep]=0;
                IF @@ROWCOUNT<>(SELECT COUNT(*) FROM @v WHERE line IS NOT NULL AND [keep]=0)
                    THROW 51007,'Act quantity deletion incomplete',1;
                UPDATE al SET qty=v.qty,qty_formula=v.formula FROM dbo.act_lines al
                    JOIN @v v ON v.line=al.id AND v.pos=al.position_id WHERE al.act_id=@act AND v.[keep]=1;
                IF @@ROWCOUNT<>(SELECT COUNT(*) FROM @v WHERE line IS NOT NULL AND [keep]=1)
                    THROW 51007,'Act quantity update incomplete',1;
                INSERT dbo.act_lines(act_id,position_id,qty,qty_formula,price,work_price)
                    SELECT @act,pos,qty,formula,price,work FROM @v WHERE line IS NULL AND [keep]=1;
                IF @@ROWCOUNT<>(SELECT COUNT(*) FROM @v WHERE line IS NULL AND [keep]=1)
                    THROW 51007,'Act quantity insertion incomplete',1;
                """;
            write.ExecuteNonQuery();
        }
        // Same Python per-line/final rounding, only once on final state.
        // The current scoped header already proves the SMR mode. The shared
        // calculation remains mandatory for positional mode; legacy callers
        // retain their original mode read and recalculation.
        if(scopedOriginal is null || scopedOriginal.Header.Identity.SmrMode=="pos")
            SqlServerDatabase.SyncActWork(conn, tx, new[] { actId });
        return true;
    }
}
