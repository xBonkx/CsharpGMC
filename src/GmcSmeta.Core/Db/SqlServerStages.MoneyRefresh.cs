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
        SqlConnection conn, SqlTransaction tx, long fullId, bool force = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var childStages = new List<(long Id, string Mode, decimal Percent,
            decimal StoredSmr, decimal Transport)>();
        using (var stageQuery = new SqlCommand(
            "SELECT id,smr_mode,smr_percent,smr_amount,transport_amount " +
            "FROM dbo.contracts WHERE stage_of=@id AND (@force=1 OR EXISTS (SELECT 1 FROM dbo.contracts signed " +
            "WHERE signed.stage_of=@id AND signed.stage_sum IS NOT NULL AND ISNULL(signed.stage_rest,0)=0)) ORDER BY id", conn, tx))
        {
            stageQuery.Parameters.Add("@id", SqlDbType.BigInt).Value = fullId;
            stageQuery.Parameters.Add("@force", SqlDbType.Bit).Value = force;
            using var cancellation = SqlReadCancellation.Register(stageQuery, token);
            using var reader = SqlReadCancellation.ExecuteReader(stageQuery, token);
            decimal D(int col) => reader.IsDBNull(col) ? 0m :
                Money.FromDouble(Convert.ToDouble(reader.GetValue(col), CultureInfo.InvariantCulture));
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                childStages.Add((
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    reader.IsDBNull(1) ? "" : reader.GetString(1),
                    D(2), D(3), D(4)));
            }
        }

        if (childStages.Count == 0) return null;
        var percentMaterials = MaterialsOfMany(conn, tx, childStages.Where(s => s.Mode == "percent").Select(s => s.Id), token);
        var calculatedSmr = ReadStageSmrMany(conn, tx, childStages
            .Where(s => s.Mode is "systems" or "pos").Select(s => (s.Id, s.Mode)), token);
        var parts = new List<ParentMoneyPart>(childStages.Count);
        foreach (var stage in childStages)
        {
            token.ThrowIfCancellationRequested();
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

    // Predict the calculated remainder contribution for a lifecycle operation.
    // The existing distribution and money rules remain authoritative. Only
    // calculated modes need an additional narrow projection; sum/systems
    // stay unchanged (new derived systems have NULL SMR; only NULL-SMR empty
    // systems can be removed by scoped remainder maintenance).
    internal static ParentMoneyPart ProjectLifecycleRestPart(SqlConnection conn, SqlTransaction tx,
        long fullId, SqlStageTargetCommand.StageMoney rest, ParentMoneyPart current,
        long? deletingStage, IReadOnlyDictionary<long, decimal>? restoringQuantities,
        CancellationToken token)
    {
        if (rest.Mode.Value is not ("percent" or "pos")) return current;
        var distribution = ReadStageDistributionCore(conn, fullId, tx, token);
        if (distribution.Remaining?.Id != rest.Id)
            throw new SqlWriteDependencyException("Изменился документ остатка.");
        var index = deletingStage is long deleted ? distribution.Stages.FindIndex(s => s.Id == deleted) : -1;
        if (deletingStage is not null && index < 0)
            throw new SqlWriteDependencyException("Удаляемый этап отсутствует в распределении.");

        using var cmd = new SqlCommand("""
            SELECT t.rules FROM dbo.contracts c LEFT JOIN dbo.tags t ON t.[key]=c.form WHERE c.id=@rest;
            SELECT p.id,p.stage_src,p.qty,p.price,p.work_price,sy.contract_id
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id IN(@full,@rest) AND p.parent_id IS NULL AND p.out_of_kp=0
            ORDER BY sy.contract_id,p.id;
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@rest", SqlDbType.BigInt).Value = rest.Id;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read()) throw new SqlWriteDependencyException("Остаток недоступен.");
        var roundRows = KsFinancialPolicy.HasRule(reader.IsDBNull(0) ? null : reader.GetString(0), "round_rows");
        if (reader.Read() || !reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначная форма остатка.");
        var sourceWork = new Dictionary<long, double>();
        var existing = new Dictionary<long, double>();
        decimal materials = 0m;
        double work = 0d;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id = SqlInteger.ReadInt64(reader, 0);
            var qty = reader.IsDBNull(2) ? 0d : reader.GetDouble(2);
            var price = Amount(reader, 3);
            var rate = reader.IsDBNull(4) ? 0d : reader.GetDouble(4);
            if (SqlInteger.ReadInt64(reader, 5) == fullId)
                sourceWork.Add(id, rate);
            else if (!reader.IsDBNull(1))
                existing.Add(SqlInteger.ReadInt64(reader, 1), qty);
            else
                Add(qty, price, rate); // independent remainder rows are not changed
        }
        if (reader.NextResult())
            throw new InvalidDataException("Unexpected remainder forecast result.");
        foreach (var row in distribution.Rows)
        {
            token.ThrowIfCancellationRequested();
            var raw = row.Rest + (index >= 0 ? row.PerStage[index] : 0m) -
                (restoringQuantities?.GetValueOrDefault(row.SrcId) ?? 0m);
            var wanted = StageAllocationCommandPolicy.ComputedRest(raw);
            var hasExisting = existing.TryGetValue(row.SrcId, out var saved);
            if (wanted <= (hasExisting ? 0.000001m : 0m)) continue;
            var qty = hasExisting && StageAllocationCommandPolicy.MatchesQuantity(Money.FromDouble(saved), wanted)
                ? saved : (double)wanted;
            if (!sourceWork.TryGetValue(row.SrcId, out var rate))
                throw new SqlWriteDependencyException("Исходная позиция остатка изменена.");
            Add(qty, row.Price, rate);
        }
        var contribution = rest.Mode.Value is "percent"
            ? StageMoneyAllocation.ParentPercent(Money.Round2(materials),
                rest.Percent.Value is double percent ? Money.FromDouble(percent) : 0m)
            : StageMoneyAllocation.RoundParent(Money.FromDouble(work));
        // The native SQL parent read after DML must match this forecast
        // exactly. A FLOAT aggregation/rounding disagreement rolls back.
        return current with { Smr = contribution };

        void Add(double qty, decimal price, double rate)
        {
            if (rest.Mode.Value is "percent")
                materials += StageMoneyAllocation.MaterialLine(Money.FromDouble(qty), price, roundRows);
            else work += qty * rate;
        }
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
        IEnumerable<(long Id, string Mode)> stages, CancellationToken token = default)
    {
        var result = new Dictionary<long, decimal>();
        foreach (var chunk in stages.Chunk(128))
        {
            token.ThrowIfCancellationRequested();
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
            using var reader = token.CanBeCanceled
                ? batch.ExecuteReaderAsync(token).GetAwaiter().GetResult()
                : batch.ExecuteReader();
            bool Read() => token.CanBeCanceled
                ? reader.ReadAsync(token).GetAwaiter().GetResult()
                : reader.Read();
            bool NextResult() => token.CanBeCanceled
                ? reader.NextResultAsync(token).GetAwaiter().GetResult()
                : reader.NextResult();
            for (var index = 0; index < chunk.Length; index++)
            {
                if (reader.FieldCount != 1 || !Read())
                    throw new InvalidDataException("Missing calculated stage SMR.");
                result.Add(chunk[index].Id, Amount(reader, 0));
                if (Read() || NextResult() != (index + 1 < chunk.Length))
                    throw new InvalidDataException("Unexpected calculated stage SMR result.");
            }
        }
        return result;
    }

    /// <summary>СМР/транспорт/ПНР этапа пропорционально материалам (stages.refresh_money);
    /// «по поз.» и «процент» считают сами; этап с «Суммой по договору» сохраняет свои суммы.</summary>
    private static bool RefreshMoney(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        bool verify = false, List<StageMoneyRefresh>? deferred = null)
    {
        var plans = ReadStageMoneyRefresh(conn, tx, fullId, [stageId], verify);
        ApplyStageMoneyRefresh(conn, tx, fullId, plans, verify && deferred is null);
        if (verify) deferred?.AddRange(plans);
        return plans.Count != 0;
    }

    // Nullable native amounts are distinct from the projected accounting amounts.
    // Includes PNR even when the previous stored value was SQL NULL.
    internal sealed record LinkedStageNativeTotals(double? Smr, double? Transport, double? Pnr);

    internal sealed record StageMoneyRefresh(long StageId, double? Smr, double Transport, double Pnr,
        IReadOnlyDictionary<long, decimal>? Systems, StageMoneyRefreshHeader Header)
    {
        public IReadOnlyDictionary<long, StageSystemMoneyWitness>? TerminalSystems { get; init; }
        public IReadOnlyDictionary<long, StageSystemMoneyWitness>? SourceSystems { get; init; }
        // Observed after linked-price DML. A future inverse caller must prove
        // these against pre-operation originals, not treat them as originals.
        public IReadOnlyDictionary<long, StageSystemMoneyWitness>? PreRefreshLinkedSystems { get; init; }
        public LinkedStageNativeTotals? PreRefreshLinkedTotals { get; init; }
        public string? SourceMaterials { get; init; }
        public string? StageMaterials { get; init; }
    }

    // Keep the native values used by the calculation, including untouched
    // mode/percent/SMR and parent amounts. A trigger must not silently change them.
    internal sealed record StageMoneyRefreshHeader(long ObjectId, SqlWriteValue Mode, SqlWriteValue Percent,
        SqlWriteValue Smr, SqlWriteValue Locked, SqlWriteValue Rest, SqlWriteValue FullMode,
        SqlWriteValue FullSmr, SqlWriteValue FullTransport, SqlWriteValue FullPnr)
    {
        internal StageMoneyRefreshHeader After(double? smr) =>
            smr is double amount ? this with { Smr = SqlWriteValue.From(amount) } : this;
    }

    private const string StageMoneyRefreshHeaderColumns =
        "s.object_id,s.smr_mode,s.smr_percent,s.smr_amount,s.locked,s.stage_rest," +
        "f.smr_mode,f.smr_amount,f.transport_amount,f.pnr_amount";

    // Capture and readback use the same eligibility, including the parent
    // object and the first contractual stage target.
    private const string StageMoneyRefreshFrom =
        " FROM dbo.contracts f JOIN dbo.contracts s ON s.stage_of=f.id AND s.object_id=f.object_id " +
        "WHERE f.id=@full AND s.stage_sum IS NULL " +
        "AND (ISNULL(s.locked,0)=0 OR ISNULL(s.stage_rest,0)=1) " +
        "AND NOT EXISTS (SELECT 1 FROM dbo.contracts signed WHERE signed.stage_of=@full " +
        "AND signed.stage_sum IS NOT NULL AND ISNULL(signed.stage_rest,0)=0) AND s.id IN (";

    private static StageMoneyRefreshHeader ReadStageMoneyRefreshHeader(
        System.Data.Common.DbDataReader reader, int start)
    {
        SqlWriteValue Native(int offset) =>
            SqlWriteValue.From(reader.IsDBNull(start + offset) ? null : reader.GetValue(start + offset));
        return new(SqlInteger.ReadInt64(reader, start), Native(1), Native(2), Native(3), Native(4), Native(5),
            Native(6), Native(7), Native(8), Native(9));
    }

    // One transaction-local plan for both the legacy refresh and the scoped
    // confirmation. It is never cached across a change of quantities.
    private static void RefreshMoneyForStages(SqlConnection conn, SqlTransaction tx, long fullId,
        IEnumerable<long> stageIds, bool verify = false, List<StageMoneyRefresh>? deferred = null,
        IReadOnlyDictionary<long, LinkedMaterialPriceWitness>? priceWitnesses = null)
    {
        foreach (var ids in stageIds.Distinct().Chunk(250))
        {
            var plans = ReadStageMoneyRefresh(conn, tx, fullId, ids, verify, priceWitnesses);
            ApplyStageMoneyRefresh(conn, tx, fullId, plans, verify && deferred is null);
            if (verify) deferred?.AddRange(plans);
        }
    }

    private static IReadOnlyList<StageMoneyRefresh> ReadStageMoneyRefresh(SqlConnection conn, SqlTransaction tx,
        long fullId, long[] ids, bool verify,
        IReadOnlyDictionary<long, LinkedMaterialPriceWitness>? priceWitnesses = null)
    {
        var eligible = new List<long>();
        var headers = new Dictionary<long, StageMoneyRefreshHeader>();
        var originals = priceWitnesses is null ? null : new Dictionary<long, LinkedStageNativeTotals>();
        string fullMode = "";
        decimal fullSmr = 0m, fullTransport = 0m, fullPnr = 0m;
        using (var read = new SqlCommand { Connection = conn, Transaction = tx })
        {
            read.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            var names = AddStageMoneyIds(read, ids);
            read.CommandText = "SELECT s.id," + StageMoneyRefreshHeaderColumns +
                (originals is null ? "" : ",s.transport_amount,s.pnr_amount") +
                StageMoneyRefreshFrom + names + ") ORDER BY s.id";
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                var header = ReadStageMoneyRefreshHeader(reader, 1);
                fullMode = reader.IsDBNull(7) ? "" : reader.GetString(7);
                fullSmr = Amount(reader, 8);
                fullTransport = Amount(reader, 9);
                fullPnr = Amount(reader, 10);
                eligible.Add(id);
                headers.Add(id, header);
                originals?.Add(id, new((double?)header.Smr.Value,
                    reader.IsDBNull(11) ? null : reader.GetDouble(11),
                    reader.IsDBNull(12) ? null : reader.GetDouble(12)));
            }
        }
        if (priceWitnesses is not null)
            RequireLinkedMaterialWitnessMembers(fullId, eligible, priceWitnesses);
        if (eligible.Count == 0) return Array.Empty<StageMoneyRefresh>();
        // Verified operations use the same material rows for the calculation and
        // the native proof. The legacy calculation keeps its existing query.
        var basis = verify ? ReadExactMaterialBasis(conn, tx, eligible.Prepend(fullId).ToArray(), priceWitnesses: priceWitnesses) : null;
        var legacyMaterials = basis is null ? MaterialsOfMany(conn, tx, eligible.Prepend(fullId)) : null;
        decimal MaterialAmount(long id) => basis is null ? legacyMaterials![id] : basis[id].Amount;
        var fullMaterials = MaterialAmount(fullId);
        var updateSmr = fullMode == "sum";
        var terminal = verify && fullMode == "systems" ? eligible.Prepend(fullId).ToDictionary(
            id => id, _ => new SortedDictionary<long, StageSystemMoneyWitness>()) : null;
        var originalSystems = terminal is not null && originals is not null
            ? new Dictionary<long, IReadOnlyDictionary<long, StageSystemMoneyWitness>>() : null;
        var systemAmounts = fullMode == "systems"
            ? ReadSystemMoneyForStages(conn, tx, fullId, eligible, terminal, originalSystems) : null;
        var result = new List<StageMoneyRefresh>(eligible.Count);
        foreach (var stageId in eligible)
        {
            var share = StageMoneyAllocation.Share(fullMaterials, MaterialAmount(stageId));
            result.Add(new(stageId, updateSmr ? (double?)StageMoneyAllocation.Proportional(fullSmr, share) : null,
                (double)StageMoneyAllocation.Proportional(fullTransport, share),
                (double)StageMoneyAllocation.Proportional(fullPnr, share),
                systemAmounts is null ? null : new SortedDictionary<long, decimal>(
                    systemAmounts[stageId].ToDictionary(p => p.Key, p => p.Value)), headers[stageId])
            {
                PreRefreshLinkedTotals = originals?[stageId],
                PreRefreshLinkedSystems = originalSystems?[stageId],
                TerminalSystems = terminal?[stageId], SourceSystems = terminal?[fullId],
                StageMaterials = basis?[stageId].Evidence, SourceMaterials = basis?[fullId].Evidence
            });
        }
        return result.AsReadOnly();
    }

    internal static StageMoneyRefresh ReadProportionalStageMoney(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId) =>
        ReadStageMoneyRefresh(conn, tx, fullId, [stageId], verify: true).SingleOrDefault()
            ?? throw new SqlWriteDependencyException("Этап больше не допускает пропорциональный расчёт.");

    internal static void ApplyProportionalStageMoney(SqlConnection conn, SqlTransaction tx, long fullId,
        StageMoneyRefresh plan)
    {
        RequireEditableStage(conn, tx, fullId, plan.StageId, StageMutationPolicy.Operation.Target);
        if (HasSignedStage(conn, tx, fullId))
            throw new SqlWriteDependencyException("Денежный режим этапа изменился.");
        // The adapter verifies this same plan after its terminal journal
        // write. Other stage refresh callers retain their existing timing.
        ApplyStageMoneyRefresh(conn, tx, fullId, [plan], verify: false);
    }

    internal static void VerifyProportionalStageMoney(SqlConnection conn, SqlTransaction tx, long fullId,
        StageMoneyRefresh plan) => VerifyRefreshedStageMoney(conn, tx, fullId, [plan]);

    private static void ApplyStageMoneyRefresh(SqlConnection conn, SqlTransaction tx, long fullId,
        IReadOnlyList<StageMoneyRefresh> plans, bool verify)
    {
        if (plans.Count == 0) return;
        var pending = new List<SqlBatchCommand>(128);
        foreach (var amounts in plans)
        {
            var stageId = amounts.StageId;
            // Preserve the original ordering of system and contract writes.
            if (amounts.Systems is { } systems)
            {
                FlushWrites();
                WriteStageSystemAmounts(conn, tx, stageId, systems);
            }
            pending.Add(CreateStageTotalsWrite(fullId, stageId,
                new(amounts.Smr, amounts.Transport, amounts.Pnr), writeSmr: amounts.Smr is not null));
            if (pending.Count == 128) FlushWrites();
        }
        FlushWrites();
        if (verify)
            VerifyRefreshedStageMoney(conn, tx, fullId, plans);

        void FlushWrites()
        {
            if (pending.Count == 0) return;
            if (SqlDmlCount.ExecuteBatch(conn, tx, pending).Any(count => count != 1))
                throw new DBConcurrencyException("Этап больше не существует или изменил принадлежность.");
            pending.Clear();
        }
    }

    // Forward refresh and exact inverse share the same target and SET list.
    // An included NULL SMR is not the same operation as leaving SMR untouched.
    internal static SqlBatchCommand CreateStageTotalsWrite(long fullId, long stageId,
        LinkedStageNativeTotals amounts, bool writeSmr)
    {
        var update = new SqlBatchCommand(
            "UPDATE dbo.contracts SET " + (writeSmr ? "smr_amount=@smr, " : "") +
            "transport_amount=@tr, pnr_amount=@pnr WHERE id=@id2 AND stage_of=@full");
        if (writeSmr)
            update.Parameters.Add("@smr", SqlDbType.Float).Value = (object?)amounts.Smr ?? DBNull.Value;
        update.Parameters.Add("@tr", SqlDbType.Float).Value = (object?)amounts.Transport ?? DBNull.Value;
        update.Parameters.Add("@pnr", SqlDbType.Float).Value = (object?)amounts.Pnr ?? DBNull.Value;
        update.Parameters.Add("@id2", SqlDbType.BigInt).Value = stageId;
        update.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        return update;
    }

    // Reuse the exact amounts already calculated for DML. The additional
    // result sets in this terminal batch only attest the native material
    // inputs; no second calculation, provider command or full row image.
    private static void VerifyRefreshedStageMoney(SqlConnection conn, SqlTransaction tx, long fullId,
        IReadOnlyList<StageMoneyRefresh> plans,
        IReadOnlyDictionary<long, LinkedMaterialPriceWitness>? priceWitnesses = null)
    {
        if (priceWitnesses is not null)
            RequireLinkedMaterialWitnessMembers(fullId, plans.Select(p => p.StageId).ToArray(), priceWitnesses);
        if (plans.Count == 0) return;
        var expected = plans.ToDictionary(p => p.StageId);
        var systems = plans.Any(p => p.Systems is not null)
            ? plans.Where(p => p.Systems is not null).ToDictionary(p => p.StageId,
                p => p.TerminalSystems ?? throw new InvalidDataException("Нет исходных данных СМР разделов."))
            : null;
        if (systems is not null)
        {
            // A deferred batch can combine plans captured on different passes.
            // One final parent snapshot must agree with every captured source.
            IReadOnlyDictionary<long, StageSystemMoneyWitness>? source = null;
            foreach (var plan in plans)
            {
                if (plan.Systems is null) continue;
                var captured = plan.SourceSystems ??
                    throw new InvalidDataException("Нет исходных разделов полного КП.");
                if (source is null) source = captured;
                else if (!ReferenceEquals(source, captured) && !source.SequenceEqual(captured))
                    throw new InvalidDataException("СМР разделов полного КП изменился между пересчётами.");
            }
            systems.Add(fullId, source ?? throw new InvalidDataException("Нет исходных разделов полного КП."));
        }
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        var names = AddStageMoneyIds(cmd, expected.Keys.ToArray());
        var materialNames = names + ",@full";
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.CommandText = "SELECT s.id,s.transport_amount,s.pnr_amount," + StageMoneyRefreshHeaderColumns +
            StageMoneyRefreshFrom + names + ");" + (systems is null ? "" :
                "SELECT contract_id,id,stage_sys_src,smr_amount FROM dbo.systems WHERE contract_id IN (" + materialNames + ");") +
            MaterialBasisSql(materialNames);
        using var reader = cmd.ExecuteReader();
        bool Exact(int col, double value) => !reader.IsDBNull(col) &&
            SqlWriteValue.From(reader.GetDouble(col)).Equals(SqlWriteValue.From(value));
        var seen = new HashSet<long>();
        while (reader.Read())
        {
            var id = SqlInteger.ReadInt64(reader, 0);
            if (!seen.Add(id) || !expected.TryGetValue(id, out var a) ||
                a.Header.After(a.Smr) != ReadStageMoneyRefreshHeader(reader, 3) ||
                !Exact(1, a.Transport) || !Exact(2, a.Pnr))
                throw new InvalidDataException("Суммы этапа не подтверждены после пересчёта.");
        }
        if (seen.Count != expected.Count || !reader.NextResult())
            throw new InvalidDataException("Нет полного денежного результата этапов.");
        if (systems is not null)
        {
            var seenSystems = new HashSet<long>();
            while (reader.Read())
            {
                var stage = SqlInteger.ReadInt64(reader, 0);
                var system = SqlInteger.ReadInt64(reader, 1);
                if (!seenSystems.Add(system) || !systems.TryGetValue(stage, out var amounts) ||
                    !amounts.TryGetValue(system, out var expectedSystem) ||
                    expectedSystem != ReadStageSystemMoneyWitness(reader, 2))
                    throw new InvalidDataException("СМР раздела этапа не подтверждены.");
            }
            if (seenSystems.Count != systems.Sum(byStage => byStage.Value.Count) || !reader.NextResult())
                throw new InvalidDataException("Нет полного результата СМР разделов.");
        }
        var materialBasis = ReadExactMaterialBasis(reader, expected.Keys.Append(fullId), calculate: false, priceWitnesses: priceWitnesses);
        foreach (var plan in plans)
            if (plan.SourceMaterials != materialBasis[fullId].Evidence ||
                plan.StageMaterials != materialBasis[plan.StageId].Evidence)
                throw new InvalidDataException("Материальная база этапа или полного КП изменилась после пересчёта.");
    }

    // Existing rule budget (see SqlStageTargetCommand.MaterialTagColumns).
    // Only native keys and the two scalar inputs of MaterialLine are read;
    // each document is processed in PK order, without retaining its rows.
    private static string MaterialBasisSql(string names) =>
        "SELECT c.id,CONVERT(varbinary(max),c.form),t.id,CONVERT(varbinary(max),t.[key])," +
        "CASE WHEN DATALENGTH(t.rules)<=32000 THEN CONVERT(varbinary(max),t.rules) END," +
        "CASE WHEN DATALENGTH(t.rules)>32000 THEN 1 ELSE 0 END " +
        "FROM dbo.contracts c LEFT JOIN dbo.tags t ON t.[key]=c.form WHERE c.id IN (" + names + ");" +
        "SELECT sy.contract_id,p.id,p.system_id,p.qty,p.price FROM dbo.positions p " +
        "JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id IN (" + names + ") " +
        "AND p.parent_id IS NULL AND p.out_of_kp=0 ORDER BY sy.contract_id,p.id;";

    internal static Dictionary<long, (decimal Amount, string Evidence)> ReadExactMaterialBasis(
        SqlConnection conn, SqlTransaction tx, long[] ids, CancellationToken token = default,
        IReadOnlyDictionary<long, LinkedMaterialPriceWitness>? priceWitnesses = null)
    {
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        cmd.CommandText = MaterialBasisSql(AddStageMoneyIds(cmd, ids));
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadExactMaterialBasis(reader, ids, calculate: true, token: token, priceWitnesses: priceWitnesses);
    }

    internal sealed record LinkedMaterialPriceWitness(long PositionId, SqlWriteValue Anchor, SqlWriteValue Actual,
        string? Baseline = null);

    private static void RequireLinkedMaterialWitnessMembers(long fullId, IReadOnlyList<long> stageIds,
        IReadOnlyDictionary<long, LinkedMaterialPriceWitness> priceWitnesses)
    {
        if (stageIds.Count != 1 || priceWitnesses.Count != 2 || !priceWitnesses.ContainsKey(fullId) ||
            !priceWitnesses.ContainsKey(stageIds[0]) || priceWitnesses.Values.Any(w => string.IsNullOrEmpty(w.Baseline)))
            throw new SqlWriteDependencyException("Изменился состав исходного КП и его этапа.");
    }

    internal static Dictionary<long, (decimal Amount, string Evidence)> ReadExactMaterialBasis(
        System.Data.Common.DbDataReader reader, IEnumerable<long> ids, bool calculate, CancellationToken token = default,
        IReadOnlyDictionary<long, LinkedMaterialPriceWitness>? priceWitnesses = null)
    {
        var documents = ids.Distinct().Order().ToArray();
        if (priceWitnesses is not null && priceWitnesses.Any(pair => !documents.Contains(pair.Key) ||
            pair.Value.PositionId <= 0 || !IsNativePrice(pair.Value.Anchor) || !IsNativePrice(pair.Value.Actual)))
            throw InvalidBasis();
        var tags = new Dictionary<long, (SqlWriteValue Form, SqlWriteValue Tag, SqlWriteValue Key, SqlWriteValue Rules)>();
        SqlWriteValue Native(int col) => SqlWriteValue.From(reader.IsDBNull(col) ? null : reader.GetValue(col));
        SqlWriteValue RawText(int col)
        {
            if (reader.IsDBNull(col)) return SqlWriteValue.From(null);
            var bytes = (byte[])reader.GetValue(col);
            if ((bytes.Length & 1) != 0 || bytes.Length > 32000) throw InvalidBasis();
            return SqlWriteValue.From(string.Create(bytes.Length / 2, bytes, static (chars, source) =>
            {
                for (var i = 0; i < chars.Length; i++)
                    chars[i] = (char)System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(i * 2, 2));
            }));
        }
        if (reader.FieldCount != 6) throw InvalidBasis();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (tags.Count >= documents.Length || reader.GetInt32(5) != 0 ||
                !tags.TryAdd(SqlInteger.ReadInt64(reader, 0), (RawText(1), Native(2), RawText(3), RawText(4))))
                throw InvalidBasis();
        }
        if (tags.Count != documents.Length || !reader.NextResult() || reader.FieldCount != 5)
            throw InvalidBasis();
        var hasRow = reader.Read();
        var result = new Dictionary<long, (decimal Amount, string Evidence)>(documents.Length);
        foreach (var id in documents)
        {
            token.ThrowIfCancellationRequested();
            if (!tags.TryGetValue(id, out var tag)) throw InvalidBasis();
            bool roundRows;
            try { roundRows = calculate && KsFinancialPolicy.HasRule(tag.Rules.Value as string, "round_rows"); }
            catch (ArgumentException ex) when (ex.InnerException is System.Text.EncoderFallbackException)
            { throw new InvalidDataException("Тег материала содержит некорректный UTF-16.", ex); }
            var total = 0m;
            var priceWitness = priceWitnesses?.GetValueOrDefault(id);
            var sawPrice = false;
            // Shared native scalar encoding: explicit NULL tags, FLOAT bits, and
            // raw UTF-16 code units, within the existing per-document byte cap.
            var evidence = SqlWriteFingerprint.ComputeEvidence(writer =>
            {
                writer.Write(id);
                SqlWriteBinaryCodec.Scalar(writer, tag.Form);
                SqlWriteBinaryCodec.Scalar(writer, tag.Tag);
                SqlWriteBinaryCodec.Scalar(writer, tag.Key);
                SqlWriteBinaryCodec.Scalar(writer, tag.Rules);
                var previous = 0L;
                while (hasRow && SqlInteger.ReadInt64(reader, 0) <= id)
                {
                    token.ThrowIfCancellationRequested();
                    var position = SqlInteger.ReadInt64(reader, 1);
                    var system = SqlInteger.ReadInt64(reader, 2);
                    if (SqlInteger.ReadInt64(reader, 0) != id || position <= previous || system <= 0)
                        throw InvalidBasis();
                    previous = position;
                    var qty = Native(3);
                    var price = Native(4);
                    writer.Write(position);
                    writer.Write(system);
                    SqlWriteBinaryCodec.Scalar(writer, qty);
                    if (priceWitness is not null && position == priceWitness.PositionId)
                    {
                        // Only the price this operation owns is excluded from
                        // baseline drift; its actual native value is proven
                        // independently. Amount still uses physical SQL values.
                        if (!price.Equals(priceWitness.Actual)) throw InvalidBasis();
                        SqlWriteBinaryCodec.Scalar(writer, priceWitness.Anchor);
                        sawPrice = true;
                    }
                    else
                        SqlWriteBinaryCodec.Scalar(writer, price);
                    if (calculate) total += StageMoneyAllocation.MaterialLine(Display(qty), Display(price), roundRows);
                    hasRow = reader.Read();
                }
            });
            if (priceWitness is not null && (!sawPrice ||
                priceWitness.Baseline is not null && !StringComparer.Ordinal.Equals(priceWitness.Baseline, evidence)))
                throw InvalidBasis();
            result.Add(id, (Money.Round2(total), evidence));
        }
        if (hasRow || reader.NextResult()) throw InvalidBasis();
        return result;

        static decimal Display(SqlWriteValue value) => value.Value is null ? 0m :
            Money.FromDouble(Convert.ToDouble(value.Value, CultureInfo.InvariantCulture));
        static bool IsNativePrice(SqlWriteValue v) => v.Value is null || v.Value is double d && double.IsFinite(d);
        static InvalidDataException InvalidBasis() => new("Нет полной исходной материальной базы этапа.");
    }

    // Only the planned proportional refresh may change native group money.
    internal static void RequireAllocationMoney(long fullId, IReadOnlySet<long> touched,
        IReadOnlyList<SqlStageTargetCommand.StageMoney> before, IReadOnlyList<SqlStageTargetCommand.StageMoney> after,
        IReadOnlyList<StageMoneyRefresh> plans)
    {
        var parent = before.Single(s => s.Id == fullId);
        var signed = before.Any(s => s.Id != fullId && !s.Rest && s.Target.Value is not null);
        var expectedIds = before.Where(s => !signed && s.Id != fullId && s.Target.Value is null &&
            (!s.Locked || s.Rest) && (touched.Contains(s.Id) || s.Rest)).Select(s => s.Id).ToHashSet();
        if (plans.Count != expectedIds.Count || !expectedIds.SetEquals(plans.Select(p => p.StageId)))
            throw new InvalidDataException("Не подтверждён состав денежного пересчёта этапов.");
        var byId = plans.ToDictionary(p => p.StageId);
        var expected = new List<SqlStageTargetCommand.StageMoney>(before.Count);
        foreach (var row in before)
        {
            if (!byId.TryGetValue(row.Id, out var plan)) { expected.Add(row); continue; }
            if (!plan.Header.FullMode.Equals(parent.Mode) || !plan.Header.FullSmr.Equals(parent.Smr) ||
                !plan.Header.FullTransport.Equals(parent.Transport) || !plan.Header.FullPnr.Equals(parent.Pnr) ||
                !plan.Header.Mode.Equals(row.Mode) || !plan.Header.Percent.Equals(row.Percent) ||
                !plan.Header.Smr.Equals(row.Smr) || plan.Smr.HasValue != (parent.Mode.Value is "sum"))
                throw new InvalidDataException("Изменились исходные денежные данные при распределении этапов.");
            expected.Add(row with { Smr = plan.Smr is double smr ? SqlWriteValue.From(smr) : row.Smr,
                Transport = SqlWriteValue.From(plan.Transport), Pnr = SqlWriteValue.From(plan.Pnr) });
        }
        if (!after.SequenceEqual(expected))
            throw new InvalidDataException("Распределение изменило непредусмотренные денежные данные этапов или полного КП.");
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
        IEnumerable<long> contractIds, CancellationToken token = default)
    {
        var result = new Dictionary<long, decimal>();
        foreach (var ids in contractIds.Distinct().Chunk(251))
        {
            token.ThrowIfCancellationRequested();
            using var command = new SqlCommand { Connection = conn, Transaction = tx };
            var names = AddStageMoneyIds(command, ids);
            command.CommandText =
                "SELECT c.id,t.rules FROM dbo.contracts c LEFT JOIN dbo.tags t ON t.[key]=c.form " +
                "WHERE c.id IN (" + names + ");" +
                "SELECT sy.contract_id,p.qty,p.price FROM dbo.positions p " +
                "JOIN dbo.systems sy ON sy.id=p.system_id " +
                "WHERE sy.contract_id IN (" + names + ") AND p.parent_id IS NULL AND p.out_of_kp=0";
            using var cancellation = SqlReadCancellation.Register(command, token);
            using var reader = SqlReadCancellation.ExecuteReader(command, token);
            var rules = new Dictionary<long, bool>();
            foreach (var id in ids) result.Add(id, 0m);
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = SqlInteger.ReadInt64(reader, 0);
                if (rules.ContainsKey(id)) continue; // same first rule row as the scalar reader
                var json = reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture);
                rules.Add(id, KsFinancialPolicy.HasRule(json, "round_rows"));
            }
            if (!reader.NextResult())
                throw new InvalidOperationException("Не получены материалы этапа.");
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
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
