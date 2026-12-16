using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    // The caller owns the transaction and protects dependencies before entering this method.
    internal static void RefreshLinkedPrices(SqlConnection conn, SqlTransaction tx, long fullId,
        IReadOnlyCollection<long> sourceIds, List<StageMoneyRefresh>? deferredMoney = null,
        IReadOnlyDictionary<long, LinkedMaterialPriceWitness>? priceWitnesses = null)
    {
        if (priceWitnesses is not null && (deferredMoney is null || sourceIds.Count != 1 ||
            !priceWitnesses.TryGetValue(fullId, out var sourcePrice) || !sourceIds.Contains(sourcePrice.PositionId)))
            throw new SqlWriteDependencyException("Недоступен точный исходный граф переноса цены.");
        if (sourceIds.Count == 0) return;
        using var sync = CreateLinkedPriceSyncCommand(conn, tx, fullId, sourceIds, deferredMoney is not null);
        var stages = new List<long>();
        using (var reader = sync.ExecuteReader())
            while (reader.Read()) stages.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
        RefreshMoneyForStages(conn, tx, fullId, stages,
            verify: deferredMoney is not null, deferred: deferredMoney, priceWitnesses: priceWitnesses);
    }

    internal static SqlCommand CreateLinkedPriceSyncCommand(SqlConnection conn, SqlTransaction? tx,
        long fullId, IReadOnlyCollection<long> sourceIds, bool deferred)
    {
        // Only the deferred caller uses the SQL 2012-compatible ID transport.
        // Eligibility, linkage, changed-row capture and unsigned act DML are shared.
        var sourceJoin = deferred
            ? "JOIN (SELECT x.n.value('(@id)[1]','bigint') AS id FROM @ids.nodes('/ids/i') AS x(n)) changes ON changes.id=src.id"
            : "JOIN OPENJSON(@ids) changes ON TRY_CONVERT(BIGINT, changes.[value])=src.id";
        var sync = new SqlCommand($"""
            SET NOCOUNT ON;
            DECLARE @stages TABLE (id BIGINT PRIMARY KEY);
            INSERT @stages (id)
            SELECT stage.id
            FROM dbo.contracts stage
            JOIN dbo.contracts full_kp ON full_kp.id=stage.stage_of AND full_kp.object_id=stage.object_id
            JOIN dbo.objects o ON o.id=full_kp.object_id
            WHERE full_kp.id=@full AND full_kp.kind=N'kp' AND full_kp.stage_of IS NULL
              AND full_kp.locked=0 AND o.archived=0 AND stage.kind=N'kp'
              AND stage.stage_sum IS NULL
              AND (stage.stage_rest=0 AND stage.locked=0 OR stage.stage_rest=1 AND
                   NOT EXISTS (SELECT 1 FROM dbo.acts a WHERE a.contract_id=stage.id));

            IF EXISTS (SELECT 1 FROM @stages)
            BEGIN
                DECLARE @changed TABLE (position_id BIGINT PRIMARY KEY, stage_id BIGINT, price FLOAT);
                UPDATE p SET price=src.price
                OUTPUT inserted.id, sy.contract_id, inserted.price INTO @changed
                FROM dbo.positions p
                JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN @stages stage ON stage.id=sy.contract_id
                JOIN dbo.positions src ON src.id=p.stage_src AND src.stage_src IS NULL
                JOIN dbo.systems src_sy ON src_sy.id=src.system_id AND src_sy.contract_id=@full
                {sourceJoin}
                WHERE p.price<>src.price;

                UPDATE line SET price=p.price
                FROM dbo.act_lines line
                JOIN @changed p ON p.position_id=line.position_id
                JOIN dbo.acts a ON a.id=line.act_id AND a.contract_id=p.stage_id
                WHERE a.signed=0;
            END;

            SELECT id FROM @stages ORDER BY id;
            """, conn, tx);
        sync.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        if (deferred)
            sync.Parameters.Add("@ids", SqlDbType.Xml).Value = new XElement("ids",
                sourceIds.Select(id => new XElement("i", new XAttribute("id", id))))
                .ToString(SaveOptions.DisableFormatting);
        else
            sync.Parameters.Add("@ids", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(sourceIds);
        return sync;
    }

    // This verifies the previously calculated proportional amounts and material
    // basis only; the price caller must also prove stage/position/act ownership.
    internal static void VerifyLinkedPriceMoney(SqlConnection conn, SqlTransaction tx, long fullId,
        IReadOnlyList<StageMoneyRefresh> deferredMoney,
        IReadOnlyDictionary<long, LinkedMaterialPriceWitness>? priceWitnesses = null) =>
        VerifyRefreshedStageMoney(conn, tx, fullId, deferredMoney, priceWitnesses);

    internal sealed record StageSystemMoneyWitness(long? SourceId, SqlWriteValue Amount);

    private static StageSystemMoneyWitness ReadStageSystemMoneyWitness(SqlDataReader reader, int start) =>
        new(reader.IsDBNull(start) ? null : SqlInteger.ReadInt64(reader, start),
            SqlWriteValue.From(reader.IsDBNull(start + 1) ? null : (object)reader.GetDouble(start + 1)));

    // All eligible stages in this bounded refresh share the same full KP.
    // Read its systems and material rows once, in the caller's transaction.
    // Preserve the original conversion (not Money.FromDouble's six decimals),
    // per-line rule and per-system accumulation; retain no position snapshots.
    private static Dictionary<long, IReadOnlyDictionary<long, decimal>> ReadSystemMoneyForStages(
        SqlConnection conn, SqlTransaction tx, long fullId, IReadOnlyList<long> stageIds,
        Dictionary<long, SortedDictionary<long, StageSystemMoneyWitness>>? terminal,
        Dictionary<long, IReadOnlyDictionary<long, StageSystemMoneyWitness>>? originals = null)
    {
        if (stageIds.Count is < 1 or > 250 || stageIds.Contains(fullId))
            throw new ArgumentException("One to 250 distinct child stages required.");
        var sources = new List<StageSystemMoneyPolicy.Source>();
        var destinations = stageIds.ToDictionary(id => id, _ => new List<StageSystemMoneyPolicy.Destination>());
        var material = new Dictionary<long, decimal>();
        long Id(SqlDataReader r,int i)=>Convert.ToInt64(r.GetValue(i),CultureInfo.InvariantCulture);
        decimal D(SqlDataReader r,int i)=>r.IsDBNull(i)?0m:
            decimal.Parse(Convert.ToDouble(r.GetValue(i),CultureInfo.InvariantCulture).ToString("R",CultureInfo.InvariantCulture),
                NumberStyles.Float,CultureInfo.InvariantCulture);
        using (var cmd = new SqlCommand { Connection = conn, Transaction = tx })
        {
            var names = AddStageMoneyIds(cmd, stageIds.Prepend(fullId).ToArray());
            cmd.CommandText = "SELECT id,contract_id,stage_sys_src,smr_amount FROM dbo.systems WHERE contract_id IN (" +
                names + ");" + """
                SELECT sy.id,p.qty,p.price,t.rules
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.contracts c ON c.id=sy.contract_id
                LEFT JOIN dbo.tags t ON t.[key]=c.form
                WHERE sy.contract_id IN (
                """ + names + ") AND p.parent_id IS NULL AND p.out_of_kp=0;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var contract = Id(reader,1);
                var id = Id(reader,0);
                if (contract == fullId)
                {
                    sources.Add(new(id,D(reader,3)));
                    terminal?[fullId].Add(id, ReadStageSystemMoneyWitness(reader, 2));
                }
                else
                {
                    var source = reader.IsDBNull(2) ? (long?)null : Id(reader,2);
                    destinations[contract].Add(new(id, source));
                    if (terminal is not null)
                        terminal[contract].Add(id, ReadStageSystemMoneyWitness(reader, 2));
                }
            }
            if (!reader.NextResult()) throw new InvalidDataException("Missing stage system materials.");
            string? lastRules = null;
            var roundRows = false;
            while (reader.Read())
            {
                var system = Id(reader,0);
                var rules = reader.IsDBNull(3) ? null : reader.GetString(3);
                if (!string.Equals(rules, lastRules, StringComparison.Ordinal))
                {
                    roundRows = KsFinancialPolicy.HasRule(rules, "round_rows");
                    lastRules = rules;
                }
                material[system] = material.GetValueOrDefault(system) +
                    StageMoneyAllocation.MaterialLine(D(reader,1),D(reader,2),roundRows);
            }
            if (reader.NextResult()) throw new InvalidDataException("Unexpected stage system materials result.");
        }
        var amounts = destinations.ToDictionary(stage => stage.Key,
            stage => StageSystemMoneyPolicy.CalculateFromMaterials(sources,stage.Value,material));
        if (terminal is not null)
            foreach (var (stage, systems) in terminal)
            {
                if (stage == fullId) continue;
                originals?.Add(stage, new SortedDictionary<long, StageSystemMoneyWitness>(systems));
                foreach (var id in systems.Keys.ToArray())
                    systems[id] = ProjectStageSystemMoneyWitness(systems[id],
                        amounts[stage].TryGetValue(id, out var value) ? value : null);
            }
        return amounts;
    }

    internal static StageSystemMoneyWitness ProjectStageSystemMoneyWitness(
        StageSystemMoneyWitness before, decimal? written) =>
        (before.SourceId, written) switch
        {
            (null, null) => before,
            (not null, decimal amount) => before with { Amount = SqlWriteValue.From((double)amount) },
            _ => throw new SqlWriteDependencyException("Не подтверждён исходный раздел полного КП.")
        };

    // Shared for proportional refresh and explicit stage system amounts.
    // The callers retain their different rounding and permission policies.
    private static void WriteStageSystemAmounts(SqlConnection conn, SqlTransaction tx, long stageId,
        IEnumerable<KeyValuePair<long, decimal>> amounts) =>
        WriteNativeStageSystemAmounts(conn, tx, stageId, amounts.Select(entry =>
            new KeyValuePair<long, double?>(entry.Key, (double)entry.Value)));

    private static void WriteNativeStageSystemAmounts(SqlConnection conn, SqlTransaction tx, long stageId,
        IEnumerable<KeyValuePair<long, double?>> amounts)
    {
        foreach (var chunk in amounts.Chunk(500))
        {
            using var update = new SqlCommand { Connection = conn, Transaction = tx };
            update.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
            var values = new string[chunk.Length];
            for (var index = 0; index < chunk.Length; index++)
            {
                values[index] = $"(@id{index},@amount{index})";
                update.Parameters.Add($"@id{index}", SqlDbType.BigInt).Value = chunk[index].Key;
                update.Parameters.Add($"@amount{index}", SqlDbType.Float).Value =
                    chunk[index].Value is double amount ? (object)amount : DBNull.Value;
            }
            update.CommandText = "UPDATE sy SET smr_amount=v.amount FROM dbo.systems sy " +
                "JOIN (VALUES " + string.Join(",", values) + ") v(id,amount) ON v.id=sy.id " +
                "WHERE sy.contract_id=@stage";
            if (SqlDmlCount.Execute(update) != chunk.Length)
                throw new DBConcurrencyException("Раздел этапа изменился.");
        }
    }
}
