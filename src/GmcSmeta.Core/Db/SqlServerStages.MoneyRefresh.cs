using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    /// <summary>Деньги полного КП при разбивке по подписанным этапам (stages.sync_parent_money).</summary>
    private static IReadOnlyList<ParentMoneyPart>? SyncParentMoney(SqlConnection conn, SqlTransaction tx, long fullId)
    {
        var parts = ReadParentMoneyParts(conn, tx, fullId);
        if (parts is not null)
        {
            var amounts = TotalParentMoney(parts);
            WriteParentMoney(conn, tx, fullId, amounts.Smr, amounts.Transport);
        }
        return parts;
    }

    // One calculation for legacy sync and scoped target confirmation. Force
    // previews the first signed target without writing it into the snapshot.
    internal static (decimal Smr, decimal Transport)? ReadParentMoney(
        SqlConnection conn, SqlTransaction tx, long fullId, bool force = false)
    {
        return ReadParentMoneyParts(conn, tx, fullId, force) is { } parts
            ? TotalParentMoney(parts) : null;
    }

    internal sealed record ParentMoneyPart(long Id, decimal Smr, decimal Transport);

    internal static (decimal Smr, decimal Transport) TotalParentMoney(IEnumerable<ParentMoneyPart> parts) =>
        (StageMoneyAllocation.RoundParent(parts.Sum(p => p.Smr)),
         StageMoneyAllocation.RoundParent(parts.Sum(p => p.Transport)));

    internal static IReadOnlyList<ParentMoneyPart>? ReadParentMoneyParts(
        SqlConnection conn, SqlTransaction tx, long fullId, bool force = false)
    {
        var childStages = new List<(long Id, string Mode, decimal Percent,
            decimal StoredSmr, decimal Transport)>();
        using (var stageQuery = new SqlCommand(
            "SELECT id,smr_mode,smr_percent,smr_amount,transport_amount " +
            "FROM dbo.contracts WHERE stage_of=@id AND (@force=1 OR EXISTS (SELECT 1 FROM dbo.contracts signed " +
            "WHERE signed.stage_of=@id AND signed.stage_sum IS NOT NULL AND ISNULL(signed.stage_rest,0)=0)) ORDER BY id", conn, tx))
        {
            stageQuery.Parameters.Add("@id", SqlDbType.BigInt).Value = fullId;
            stageQuery.Parameters.Add("@force", SqlDbType.Bit).Value = force;
            using var reader = stageQuery.ExecuteReader();
            decimal D(int col) => reader.IsDBNull(col) ? 0m :
                Money.FromDouble(Convert.ToDouble(reader.GetValue(col), CultureInfo.InvariantCulture));
            while (reader.Read())
                childStages.Add((
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    reader.IsDBNull(1) ? "" : reader.GetString(1),
                    D(2), D(3), D(4)));
        }

        if (childStages.Count == 0) return null;
        var percentMaterials = MaterialsOfMany(conn, tx, childStages.Where(s => s.Mode == "percent").Select(s => s.Id));
        var calculatedSmr = ReadStageSmrMany(conn, tx, childStages
            .Where(s => s.Mode is "systems" or "pos").Select(s => (s.Id, s.Mode)));
        var parts = new List<ParentMoneyPart>(childStages.Count);
        foreach (var stage in childStages)
        {
            decimal contribution = stage.StoredSmr;
            if (stage.Mode == "percent")
            {
                contribution = StageMoneyAllocation.ParentPercent(percentMaterials[stage.Id], stage.Percent);
            }
            else if (stage.Mode == "systems" || stage.Mode == "pos")
            {
                contribution = StageMoneyAllocation.RoundParent(calculatedSmr[stage.Id]);
            }
            parts.Add(new(stage.Id, contribution, stage.Transport));
        }
        return parts.AsReadOnly();
    }

    internal static void WriteParentMoney(SqlConnection conn, SqlTransaction tx, long fullId,
        decimal smr, decimal transport)
    {
        using var update = new SqlCommand(
            "UPDATE dbo.contracts SET smr_mode=N'sum', smr_amount=@smr, transport_amount=@tr WHERE id=@id", conn, tx);
        update.Parameters.Add("@smr", SqlDbType.Float).Value = (double)smr;
        update.Parameters.Add("@tr", SqlDbType.Float).Value = (double)transport;
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = fullId;
        if (SqlDmlCount.Execute(update) != 1)
            throw new DBConcurrencyException("Полное КП больше не существует.");
    }

    // Same scalar query per stage as the original parent/UI reader. Batch
    // independent reads, retaining native FLOAT SUM and distinct rounding at
    // the callers. No SQL SUM of different stages or rounded line rewrite.
    private static Dictionary<long, decimal> ReadStageSmrMany(SqlConnection conn, SqlTransaction tx,
        IEnumerable<(long Id, string Mode)> stages)
    {
        var result = new Dictionary<long, decimal>();
        foreach (var chunk in stages.Chunk(128))
        {
            using var batch = new SqlBatch(conn, tx);
            foreach (var stage in chunk)
            {
                var query = stage.Mode switch
                {
                    "systems" => "SELECT COALESCE(SUM(smr_amount),0) FROM dbo.systems WHERE contract_id=@stage",
                    "pos" => "SELECT COALESCE(SUM(p.qty*ISNULL(p.work_price,0)),0) " +
                        "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
                        "WHERE sy.contract_id=@stage AND p.parent_id IS NULL AND p.out_of_kp=0",
                    _ => throw new ArgumentException("Unsupported calculated stage SMR mode.")
                };
                var command = new SqlBatchCommand(query);
                command.Parameters.Add("@stage", SqlDbType.BigInt).Value = stage.Id;
                batch.BatchCommands.Add(command);
            }
            using var reader = batch.ExecuteReader();
            for (var index = 0; index < chunk.Length; index++)
            {
                if (reader.FieldCount != 1 || !reader.Read())
                    throw new InvalidDataException("Missing calculated stage SMR.");
                result.Add(chunk[index].Id, Amount(reader, 0));
                if (reader.Read() || reader.NextResult() != (index + 1 < chunk.Length))
                    throw new InvalidDataException("Unexpected calculated stage SMR result.");
            }
        }
        return result;
    }

    /// <summary>СМР/транспорт/ПНР этапа пропорционально материалам (stages.refresh_money);
    /// «по поз.» и «процент» считают сами; этап с «Суммой по договору» сохраняет свои суммы.</summary>
    private static void RefreshMoney(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        bool verify = false) =>
        RefreshMoneyForStages(conn, tx, fullId, [stageId], verify);

    internal sealed record StageMoneyRefresh(long StageId, double? Smr, double Transport, double Pnr,
        IReadOnlyDictionary<long, decimal>? Systems);

    // One transaction-local plan for both the legacy refresh and the scoped
    // confirmation. It is never cached across a change of quantities.
    private static void RefreshMoneyForStages(SqlConnection conn, SqlTransaction tx, long fullId,
        IEnumerable<long> stageIds, bool verify = false)
    {
        foreach (var ids in stageIds.Distinct().Chunk(250))
            ApplyStageMoneyRefresh(conn, tx, fullId, ReadStageMoneyRefresh(conn, tx, fullId, ids), verify);
    }

    private static IReadOnlyList<StageMoneyRefresh> ReadStageMoneyRefresh(SqlConnection conn, SqlTransaction tx,
        long fullId, long[] ids)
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
        if (eligible.Count == 0) return Array.Empty<StageMoneyRefresh>();
        var materials = MaterialsOfMany(conn, tx, eligible.Prepend(fullId));
        var fullMaterials = materials[fullId];
        var updateSmr = fullMode == "sum";
        var systemAmounts = fullMode == "systems"
            ? ReadSystemMoneyForStages(conn, tx, fullId, eligible) : null;
        var result = new List<StageMoneyRefresh>(eligible.Count);
        foreach (var stageId in eligible)
        {
            var share = StageMoneyAllocation.Share(fullMaterials, materials[stageId]);
            result.Add(new(stageId, updateSmr ? (double?)StageMoneyAllocation.Proportional(fullSmr, share) : null,
                (double)StageMoneyAllocation.Proportional(fullTransport, share),
                (double)StageMoneyAllocation.Proportional(fullPnr, share),
                systemAmounts is null ? null : new SortedDictionary<long, decimal>(
                    systemAmounts[stageId].ToDictionary(p => p.Key, p => p.Value))));
        }
        return result.AsReadOnly();
    }

    internal static StageMoneyRefresh ReadProportionalStageMoney(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId) =>
        ReadStageMoneyRefresh(conn, tx, fullId, [stageId]).SingleOrDefault()
            ?? throw new SqlWriteDependencyException("Этап больше не допускает пропорциональный расчёт.");

    internal static void ApplyProportionalStageMoney(SqlConnection conn, SqlTransaction tx, long fullId,
        StageMoneyRefresh plan)
    {
        RequireEditableStage(conn, tx, fullId, plan.StageId, StageMutationPolicy.Operation.Target);
        if (HasSignedStage(conn, tx, fullId))
            throw new SqlWriteDependencyException("Денежный режим этапа изменился.");
        ApplyStageMoneyRefresh(conn, tx, fullId, [plan], verify: true);
    }

    private static void ApplyStageMoneyRefresh(SqlConnection conn, SqlTransaction tx, long fullId,
        IReadOnlyList<StageMoneyRefresh> plans, bool verify)
    {
        if (plans.Count == 0) return;
        var pending = new List<SqlBatchCommand>(128);
        var expected = verify ? new Dictionary<long, (double? Smr, double Transport, double Pnr)>() : null;
        var systemAmounts = verify && plans.Any(p => p.Systems is not null)
            ? new Dictionary<long, IReadOnlyDictionary<long, decimal>>() : null;
        foreach (var amounts in plans)
        {
            var stageId = amounts.StageId;
            expected?.Add(stageId, (amounts.Smr, amounts.Transport, amounts.Pnr));
            // Preserve the original ordering of system and contract writes.
            if (amounts.Systems is { } systems)
            {
                FlushWrites();
                WriteStageSystemAmounts(conn, tx, stageId, systems);
                systemAmounts?.Add(stageId, systems);
            }
            var update = new SqlBatchCommand(
                "UPDATE dbo.contracts SET " + (amounts.Smr is not null ? "smr_amount=@smr, " : "") +
                "transport_amount=@tr, pnr_amount=@pnr WHERE id=@id2 AND stage_of=@full");
            if (amounts.Smr is double smr)
                update.Parameters.Add("@smr", SqlDbType.Float).Value = smr;
            update.Parameters.Add("@tr", SqlDbType.Float).Value = amounts.Transport;
            update.Parameters.Add("@pnr", SqlDbType.Float).Value = amounts.Pnr;
            update.Parameters.Add("@id2", SqlDbType.BigInt).Value = stageId;
            update.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            pending.Add(update);
            if (pending.Count == 128) FlushWrites();
        }
        FlushWrites();
        if (expected is not null)
            VerifyRefreshedStageMoney(conn, tx, expected, systemAmounts);

        void FlushWrites()
        {
            if (pending.Count == 0) return;
            if (SqlDmlCount.ExecuteBatch(conn, tx, pending).Any(count => count != 1))
                throw new DBConcurrencyException("Этап больше не существует или изменил принадлежность.");
            pending.Clear();
        }
    }

    // Reuse the exact amounts already calculated for DML; no second money
    // formula or material scan. Scoped creation requests this native readback.
    private static void VerifyRefreshedStageMoney(SqlConnection conn, SqlTransaction tx,
        Dictionary<long, (double? Smr, double Transport, double Pnr)> expected,
        Dictionary<long, IReadOnlyDictionary<long, decimal>>? systems)
    {
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        var names = AddStageMoneyIds(cmd, expected.Keys.ToArray());
        cmd.CommandText = "SELECT id,smr_amount,transport_amount,pnr_amount FROM dbo.contracts WHERE id IN (" +
            names + ");" + (systems is null ? "" :
                "SELECT contract_id,id,smr_amount FROM dbo.systems WHERE contract_id IN (" + names + ");");
        using var reader = cmd.ExecuteReader();
        bool Exact(int col, double value) => !reader.IsDBNull(col) &&
            SqlWriteValue.From(reader.GetDouble(col)).Equals(SqlWriteValue.From(value));
        var seen = new HashSet<long>();
        while (reader.Read())
        {
            var id = SqlInteger.ReadInt64(reader, 0);
            if (!seen.Add(id) || !expected.TryGetValue(id, out var a) ||
                a.Smr is double smr && !Exact(1, smr) || !Exact(2, a.Transport) || !Exact(3, a.Pnr))
                throw new InvalidDataException("Суммы этапа не подтверждены после пересчёта.");
        }
        if (seen.Count != expected.Count || reader.NextResult() != (systems is not null))
            throw new InvalidDataException("Нет полного денежного результата этапов.");
        if (systems is null) return;
        var seenSystems = new HashSet<long>();
        while (reader.Read())
        {
            var stage = SqlInteger.ReadInt64(reader, 0);
            var system = SqlInteger.ReadInt64(reader, 1);
            if (!seenSystems.Add(system) || !systems.TryGetValue(stage, out var amounts) ||
                !amounts.TryGetValue(system, out var value) || !Exact(2, (double)value))
                throw new InvalidDataException("СМР раздела этапа не подтверждены.");
        }
        if (seenSystems.Count != systems.Values.Sum(a => a.Count) || reader.NextResult())
            throw new InvalidDataException("Нет полного результата СМР разделов.");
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
                rules.Add(id, KsFinancialPolicy.HasRule(json, "round_rows"));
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
