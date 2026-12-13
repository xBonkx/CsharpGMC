using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    /// <summary>Деньги полного КП при разбивке по подписанным этапам (stages.sync_parent_money).</summary>
    private static void SyncParentMoney(SqlConnection conn, SqlTransaction tx, long fullId)
    {
        var childStages = new List<(long Id, string Mode, decimal Percent,
            decimal StoredSmr, decimal Transport)>();
        using (var stageQuery = new SqlCommand(
            "SELECT id,smr_mode,smr_percent,smr_amount,transport_amount " +
            "FROM dbo.contracts WHERE stage_of=@id AND EXISTS (SELECT 1 FROM dbo.contracts signed " +
            "WHERE signed.stage_of=@id AND signed.stage_sum IS NOT NULL AND ISNULL(signed.stage_rest,0)=0) ORDER BY id", conn, tx))
        {
            stageQuery.Parameters.Add("@id", SqlDbType.BigInt).Value = fullId;
            using var reader = stageQuery.ExecuteReader();
            decimal D(int col) => reader.IsDBNull(col) ? 0m :
                Money.FromDouble(Convert.ToDouble(reader.GetValue(col), CultureInfo.InvariantCulture));
            while (reader.Read())
                childStages.Add((
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    reader.IsDBNull(1) ? "" : reader.GetString(1),
                    D(2), D(3), D(4)));
        }

        if (childStages.Count == 0) return;
        var percentMaterials = MaterialsOfMany(conn, tx, childStages.Where(s => s.Mode == "percent").Select(s => s.Id));
        decimal smr = 0m, transport = 0m;
        foreach (var stage in childStages)
        {
            decimal contribution = stage.StoredSmr;
            if (stage.Mode == "percent")
            {
                contribution = StageMoneyAllocation.ParentPercent(percentMaterials[stage.Id], stage.Percent);
            }
            else if (stage.Mode == "systems" || stage.Mode == "pos")
            {
                var query = stage.Mode == "systems"
                    ? "SELECT COALESCE(SUM(smr_amount),0) FROM dbo.systems WHERE contract_id=@stage"
                    : "SELECT COALESCE(SUM(p.qty*ISNULL(p.work_price,0)),0) " +
                      "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
                      "WHERE sy.contract_id=@stage AND p.parent_id IS NULL AND p.out_of_kp=0";
                using var total = new SqlCommand(query, conn, tx);
                total.Parameters.Add("@stage", SqlDbType.BigInt).Value = stage.Id;
                contribution = StageMoneyAllocation.RoundParent(Money.FromDouble(Convert.ToDouble(
                    total.ExecuteScalar() ?? 0d, CultureInfo.InvariantCulture)));
            }
            smr += contribution;
            transport += stage.Transport;
        }
        smr = StageMoneyAllocation.RoundParent(smr);
        transport = StageMoneyAllocation.RoundParent(transport);
        using var update = new SqlCommand(
            "UPDATE dbo.contracts SET smr_mode=N'sum', smr_amount=@smr, transport_amount=@tr WHERE id=@id", conn, tx);
        update.Parameters.Add("@smr", SqlDbType.Float).Value = (double)smr;
        update.Parameters.Add("@tr", SqlDbType.Float).Value = (double)transport;
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = fullId;
        update.ExecuteNonQuery();
    }

    /// <summary>СМР/транспорт/ПНР этапа пропорционально материалам (stages.refresh_money);
    /// «по поз.» и «процент» считают сами; этап с «Суммой по договору» сохраняет свои суммы.</summary>
    private static void RefreshMoney(SqlConnection conn, SqlTransaction tx, long fullId, long stageId) =>
        RefreshMoneyForStages(conn, tx, fullId, [stageId]);

    // The full KP values/materials are invariant during this refresh: only
    // stage contract money and linked system amounts are written. No cache
    // survives the caller's transaction or any subsequent quantity change.
    private static void RefreshMoneyForStages(SqlConnection conn, SqlTransaction tx, long fullId,
        IEnumerable<long> stageIds)
    {
        foreach (var ids in stageIds.Distinct().Chunk(250))
        {
            var eligible = new List<long>();
            string fullMode = "";
            decimal fullSmr = 0m, fullTransport = 0m, fullPnr = 0m;
            using (var read = new SqlCommand { Connection = conn, Transaction = tx })
            {
                read.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
                var names = AddStageMoneyIds(read, ids);
                read.CommandText = """
                    SELECT f.smr_mode,f.smr_amount,f.transport_amount,f.pnr_amount,s.id
                    FROM dbo.contracts f CROSS JOIN dbo.contracts s
                    WHERE f.id=@full AND s.stage_of=f.id AND s.object_id=f.object_id AND s.stage_sum IS NULL
                      AND (ISNULL(s.locked,0)=0 OR ISNULL(s.stage_rest,0)=1)
                      AND NOT EXISTS (SELECT 1 FROM dbo.contracts signed WHERE signed.stage_of=@full
                          AND signed.stage_sum IS NOT NULL AND ISNULL(signed.stage_rest,0)=0)
                      AND s.id IN (
                    """ + names + ") ORDER BY s.id";
                using var reader = read.ExecuteReader();
                while (reader.Read())
                {
                    fullMode = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    fullSmr = Amount(reader, 1);
                    fullTransport = Amount(reader, 2);
                    fullPnr = Amount(reader, 3);
                    eligible.Add(SqlInteger.ReadInt64(reader, 4));
                }
            }
            if (eligible.Count == 0) continue;
            var materials = MaterialsOfMany(conn, tx, eligible.Prepend(fullId));
            var fullMaterials = materials[fullId];
            var updateSmr = fullMode == "sum";
            var pending = new List<SqlBatchCommand>(128);
            foreach (var stageId in eligible)
            {
                var share = StageMoneyAllocation.Share(fullMaterials, materials[stageId]);
                // System-level refresh retains its original ordering relative to
                // the contract update. Flush before the next system refresh.
                if (fullMode == "systems")
                {
                    FlushWrites();
                    RefreshSystemMoney(conn, tx, fullId, stageId);
                }
                var update = new SqlBatchCommand(
                    "UPDATE dbo.contracts SET " + (updateSmr ? "smr_amount=@smr, " : "") +
                    "transport_amount=@tr, pnr_amount=@pnr WHERE id=@id2 AND stage_of=@full");
                if (updateSmr)
                    update.Parameters.Add("@smr", SqlDbType.Float).Value =
                        (double)StageMoneyAllocation.Proportional(fullSmr, share);
                update.Parameters.Add("@tr", SqlDbType.Float).Value =
                    (double)StageMoneyAllocation.Proportional(fullTransport, share);
                update.Parameters.Add("@pnr", SqlDbType.Float).Value =
                    (double)StageMoneyAllocation.Proportional(fullPnr, share);
                update.Parameters.Add("@id2", SqlDbType.BigInt).Value = stageId;
                update.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
                pending.Add(update);
                if (pending.Count == 128) FlushWrites();
            }
            FlushWrites();

            void FlushWrites()
            {
                if (pending.Count == 0) return;
                if (SqlDmlCount.ExecuteBatch(conn, tx, pending).Any(count => count != 1))
                    throw new DBConcurrencyException("Этап больше не существует или изменил принадлежность.");
                pending.Clear();
            }
        }
    }

    private static string AddStageMoneyIds(SqlCommand command, long[] ids)
    {
        var names = new string[ids.Length];
        for (var index = 0; index < ids.Length; index++)
        {
            names[index] = "@doc" + index.ToString(CultureInfo.InvariantCulture);
            command.Parameters.Add(names[index], SqlDbType.BigInt).Value = ids[index];
        }
        return string.Join(",", names);
    }

    private static decimal MaterialsOf(SqlConnection conn, SqlTransaction tx, long contractId) =>
        MaterialsOfMany(conn, tx, [contractId])[contractId];

    private static Dictionary<long, decimal> MaterialsOfMany(SqlConnection conn, SqlTransaction tx,
        IEnumerable<long> contractIds)
    {
        var result = new Dictionary<long, decimal>();
        foreach (var ids in contractIds.Distinct().Chunk(251))
        {
            using var command = new SqlCommand { Connection = conn, Transaction = tx };
            var names = AddStageMoneyIds(command, ids);
            command.CommandText =
                "SELECT c.id,t.rules FROM dbo.contracts c LEFT JOIN dbo.tags t ON t.[key]=c.form " +
                "WHERE c.id IN (" + names + ");" +
                "SELECT sy.contract_id,p.qty,p.price FROM dbo.positions p " +
                "JOIN dbo.systems sy ON sy.id=p.system_id " +
                "WHERE sy.contract_id IN (" + names + ") AND p.parent_id IS NULL AND p.out_of_kp=0";
            using var reader = command.ExecuteReader();
            var rules = new Dictionary<long, bool>();
            foreach (var id in ids) result.Add(id, 0m);
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                if (rules.ContainsKey(id)) continue; // same first rule row as the scalar reader
                var json = reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture);
                var roundRows = false;
                if (!string.IsNullOrWhiteSpace(json))
                {
                    try
                    {
                        using var parsed = System.Text.Json.JsonDocument.Parse(json);
                        roundRows = parsed.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                            parsed.RootElement.TryGetProperty("round_rows", out var option) &&
                            option.ValueKind == System.Text.Json.JsonValueKind.True;
                    }
                    catch (System.Text.Json.JsonException) { /* same as TagRules.Load */ }
                }
                rules.Add(id, roundRows);
            }
            if (!reader.NextResult())
                throw new InvalidOperationException("Не получены материалы этапа.");
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                var qty = Amount(reader, 1);
                var price = Amount(reader, 2);
                result[id] += StageMoneyAllocation.MaterialLine(qty, price, rules.GetValueOrDefault(id));
            }
            foreach (var id in ids) result[id] = Money.Round2(result[id]);
        }
        return result;
    }

}
