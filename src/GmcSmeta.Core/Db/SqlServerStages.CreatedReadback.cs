using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    // Prove the newly created document and its complete clone graph. For a
    // remainder the provisional receipt has already been written.
    internal static void VerifyCreatedStage(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, bool rest, IReadOnlyList<StageTableRow>? distribution,
        IReadOnlyList<SqlStageTargetCommand.StageMoney> beforeMoney, string? sourceDigest)
    {
        if (rest != (sourceDigest is not null))
            throw new ArgumentException("A remainder requires its original source proof.", nameof(sourceDigest));
        using var cmd = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.contracts s JOIN dbo.contracts f ON f.id=s.stage_of
            WHERE s.id=@stage AND f.id=@full AND s.object_id=f.object_id AND s.kind=N'kp'
              AND s.stage_rest=@rest AND s.locked=@rest AND s.stage_sum IS NULL AND s.base_contract_id IS NULL
              AND NOT EXISTS (SELECT s.company_id,s.agreement_id,CONVERT(varbinary(max),s.number),
                  CONVERT(varbinary(max),s.[date]),s.vat_rate,CONVERT(varbinary(max),s.smr_mode),
                  s.smr_percent,CONVERT(varbinary(max),s.kp_phase),CONVERT(varbinary(max),s.form),CONVERT(varbinary(max),s.m2_mode)
                  EXCEPT SELECT f.company_id,f.agreement_id,CONVERT(varbinary(max),f.number),
                  CONVERT(varbinary(max),f.[date]),f.vat_rate,CONVERT(varbinary(max),f.smr_mode),
                  f.smr_percent,CONVERT(varbinary(max),f.kp_phase),CONVERT(varbinary(max),f.form),CONVERT(varbinary(max),f.m2_mode))
              AND ((@rest=1 AND NOT EXISTS(SELECT 1 FROM dbo.contracts k WHERE k.stage_of=f.id
                    AND k.stage_rest=0 AND k.stage_sum IS NOT NULL)) OR
                   (s.smr_amount=0 AND s.transport_amount=0 AND s.pnr_amount=0))
              AND (@rest=0 OR f.smr_mode=N'sum' OR s.smr_amount=0);
            """ + "\n" + StageGraphSql + "\n" + """
            SELECT id,stage_rest,locked,form,stage_sum,smr_mode,smr_percent,smr_amount,transport_amount,pnr_amount
            FROM dbo.contracts WHERE id=@full OR (@rest=1 AND stage_of=@full AND id<>@stage) ORDER BY id;
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        cmd.Parameters.Add("@rest", SqlDbType.Bit).Value = rest;
        cmd.Parameters.Add("@existingCopy", SqlDbType.Bit).Value = false;
        if (rest) SqlStageCreationCommand.AppendRestDigestRead(cmd, createdRest: stageId);
        using var r = cmd.ExecuteReader();
        if (!r.Read() || SqlInteger.ReadInt64(r, 0) != 1 || r.Read() || !r.NextResult())
            throw new InvalidDataException("Не подтверждены реквизиты созданного этапа.");
        VerifyStageGraph(r, rest, distribution, existingCopy: false, default);
        // A normal creation shares sibling state locks: independent sibling
        // edits remain legal. Creating the derived rest owns all group states.
        if (!r.NextResult()) throw new InvalidDataException("Нет денежного результата создания этапа.");
        foreach (var expected in beforeMoney.Where(s => rest || s.Id == fullId))
            if (!r.Read() || SqlStageTargetCommand.ReadStageMoneyRow(r) != expected)
                throw new InvalidDataException("Создание этапа изменило чужие денежные данные.");
        if (r.Read() || r.NextResult() != rest) throw new InvalidDataException("Unexpected stage creation readback.");
        if (rest && !StringComparer.Ordinal.Equals(sourceDigest, SqlStageCreationCommand.ReadRestDigestResults(r, default)))
            throw new InvalidDataException("Изменились исходные количества или состав этапов после создания остатка.");
    }

    // Archive changes only member markers. The caller owns the complete
    // group's State/Identity/Structure/Membership/Aggregate scopes and exact
    // native headers. Prove the existing derived remainder without requiring
    // an active marker (the same proof runs after journalled archive).
    internal static string ReadRestArchiveProof(SqlConnection conn, SqlTransaction tx,
        long fullId, long restId, CancellationToken token)
    {
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted) ||
            fullId <= 0 || restId <= 0 || fullId == restId)
            throw new SqlWriteDependencyException("Не подтверждён снимок остатка.");
        var distribution = ReadStageDistributionCore(conn, fullId, tx, token);
        if (distribution.Remaining?.Id != restId)
            throw new SqlWriteDependencyException("Изменился документ остатка.");
        return ReadExistingRestGraph(conn, tx, fullId, restId, distribution.Rows, token);
    }

    private static string ReadExistingRestGraph(SqlConnection conn, SqlTransaction tx,
        long fullId, long restId, IReadOnlyList<StageTableRow> rows, CancellationToken token,
        EmptyRestQuantities? empty = null)
    {
        using var cmd = new SqlCommand(StageGraphSql, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = restId;
        cmd.Parameters.Add("@rest", SqlDbType.Bit).Value = true;
        cmd.Parameters.Add("@existingCopy", SqlDbType.Bit).Value = true;
        if (empty is not null) cmd.CommandText += "\n" + EmptyRestQuantities.Sql;
        // Only empty-rest inspection excludes the rest identity: the source digest
        // must describe the same inputs after removal or after restoration to a fresh ID.
        SqlStageCreationCommand.AppendRestDigestRead(cmd, includeExistingRest: empty is null,
            createdRest: empty is null ? null : restId);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        VerifyStageGraph(reader, true, rows, existingCopy: true, token);
        if (!reader.NextResult()) throw new InvalidDataException("Нет полного исходного снимка остатка.");
        var digest = SqlStageCreationCommand.ReadRestDigestResults(reader, token,
            empty is null ? null : empty.Observe);
        empty?.Complete();
        return digest;
    }

    private const string StageGraphSql = """
            SELECT p.id,p.stage_src,p.parent_id,pr.stage_src,sy.stage_sys_src,src.system_id,src.parent_id,
                   p.qty,src.qty,p.formulas,src.formulas,
                   CASE WHEN srcSy.contract_id=@full AND src.out_of_kp=0 AND p.out_of_kp=0 AND p.source_row IS NULL
                    AND (@existingCopy=1 OR NOT EXISTS(SELECT p.catalog_item_id,CONVERT(varbinary(max),p.num),CONVERT(varbinary(max),p.basis),
                        CONVERT(varbinary(max),p.name),CONVERT(varbinary(max),p.unit),p.price,p.purchase_price,
                        CONVERT(varbinary(max),p.note),CONVERT(varbinary(max),p.extra_json),p.[order],p.area_manual,
                        p.work_price,CONVERT(varbinary(max),p.cost_note),CONVERT(varbinary(max),p.cost_color),p.work_sell,p.work_cost
                        EXCEPT SELECT src.catalog_item_id,CONVERT(varbinary(max),src.num),CONVERT(varbinary(max),src.basis),
                        CONVERT(varbinary(max),src.name),CONVERT(varbinary(max),src.unit),src.price,src.purchase_price,
                        CONVERT(varbinary(max),src.note),CONVERT(varbinary(max),src.extra_json),src.[order],src.area_manual,
                        src.work_price,CONVERT(varbinary(max),src.cost_note),CONVERT(varbinary(max),src.cost_color),src.work_sell,src.work_cost))
                    THEN 1 ELSE 0 END,
                   sy.id,pr.system_id
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            LEFT JOIN dbo.positions pr ON pr.id=p.parent_id
            LEFT JOIN dbo.positions src ON src.id=p.stage_src
            LEFT JOIN dbo.systems srcSy ON srcSy.id=src.system_id
            WHERE sy.contract_id=@stage ORDER BY p.id;
            SELECT p.id,p.parent_id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE @rest=1 AND sy.contract_id=@full AND p.parent_id IS NOT NULL AND p.out_of_kp=0 ORDER BY p.id;
            SELECT sy.id,sy.stage_sys_src,sy.parent_id,pr.stage_sys_src,src.parent_id,
                CASE WHEN src.contract_id=@full AND sy.source_num=N''
                    AND NOT EXISTS(SELECT CONVERT(varbinary(max),sy.name),sy.[order],CONVERT(varbinary(max),sy.heading)
                        EXCEPT SELECT CONVERT(varbinary(max),src.name),src.[order],CONVERT(varbinary(max),src.heading))
                    THEN 1 ELSE 0 END
            FROM dbo.systems sy LEFT JOIN dbo.systems pr ON pr.id=sy.parent_id
            LEFT JOIN dbo.systems src ON src.id=sy.stage_sys_src
            WHERE sy.contract_id=@stage ORDER BY sy.id;
            """;

    internal static void VerifyStageGraph(IDataReader r, bool rest, IReadOnlyList<StageTableRow>? distribution,
        bool existingCopy, CancellationToken token)
    {
        var roots = rest ? (distribution ?? throw new ArgumentNullException(nameof(distribution)))
            .Select(r => (Row: r, Quantity: StageAllocationCommandPolicy.ComputedRest(r.Rest)))
            .Where(x => x.Quantity > 0m).ToDictionary(x => x.Row.SrcId) : null;
        long? NullableId(int i) => r.IsDBNull(i) ? null : SqlInteger.ReadInt64(r, i);
        var copied = new HashSet<long>();
        var copiedRoots = new HashSet<long>();
        var usedSystems = new HashSet<long>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            if (roots is null || r.IsDBNull(1) || r.GetInt32(11) != 1 ||
                NullableId(4) != NullableId(5) || r.IsDBNull(7) || !copied.Add(SqlInteger.ReadInt64(r, 1)))
                throw new InvalidDataException("Неверная копия позиции остатка.");
            var source = SqlInteger.ReadInt64(r, 1);
            var parent = NullableId(6);
            if (NullableId(3) != parent || (NullableId(2) is null) != (parent is null) ||
                parent is not null && NullableId(12) != NullableId(13))
                throw new InvalidDataException("Не подтверждена связь комплектующего остатка.");
            if (!roots.TryGetValue(parent ?? source, out var expected))
                throw new InvalidDataException("Лишняя позиция остатка.");
            double qty;
            if (parent is null)
            {
                copiedRoots.Add(source);
                qty = (double)expected.Quantity;
            }
            else
            {
                qty = StageAllocationCommandPolicy.ScaleChild(r.IsDBNull(8) ? 0d : r.GetDouble(8),
                    expected.Row.Qty, expected.Quantity);
            }
            if (!SqlWriteValue.From(r.GetDouble(7)).Equals(SqlWriteValue.From(qty)) ||
                (existingCopy ? !RestComponentFormulaIsDerived(r.IsDBNull(9) ? null : r.GetString(9)) :
                    r.IsDBNull(9) || r.GetString(9) != StageQtyFormulas(r.IsDBNull(10) ? null : r.GetString(10), null)))
                throw new InvalidDataException("Не подтверждены количество или формулы остатка.");
            usedSystems.Add(SqlInteger.ReadInt64(r, 12));
        }
        if (roots is not null && copiedRoots.Count != roots.Count || !r.NextResult())
            throw new InvalidDataException("Нет полного состава позиций остатка.");
        var expectedCount = roots?.Count ?? 0;
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            if (roots is null || !roots.ContainsKey(SqlInteger.ReadInt64(r, 1))) continue;
            expectedCount++;
            if (!copied.Contains(SqlInteger.ReadInt64(r, 0)))
                throw new InvalidDataException("Не скопировано комплектующее остатка.");
        }
        if (copied.Count != expectedCount || !r.NextResult())
            throw new InvalidDataException("Не подтверждён состав комплектующих остатка.");
        var systems = new Dictionary<long, long?>();
        var sourceSystems = new HashSet<long>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            if (!rest || r.IsDBNull(1) || r.GetInt32(5) != 1 || !sourceSystems.Add(SqlInteger.ReadInt64(r, 1)) ||
                NullableId(3) != NullableId(4) || (NullableId(2) is null) != (NullableId(4) is null))
                throw new InvalidDataException("Не подтверждена копия раздела остатка.");
            systems.Add(SqlInteger.ReadInt64(r, 0), NullableId(2));
        }
        var needed = new HashSet<long>();
        foreach (var system in usedSystems)
        {
            long? next = system;
            var path = new HashSet<long>();
            while (next is long id)
            {
                if (!path.Add(id) || !systems.TryGetValue(id, out next))
                    throw new InvalidDataException("Неверная иерархия разделов остатка.");
                needed.Add(id);
            }
        }
        if (needed.Count != systems.Count)
            throw new InvalidDataException("Лишние разделы созданного этапа.");
    }
}
