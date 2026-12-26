using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Stage-specific finance editor, isolated from the shared cost/SMR modules.
/// Uses their stored amounts and the existing parent-money synchronization.
/// </summary>
public static partial class SqlServerStages
{
    public sealed record StageMoneyInfo(long StageId, long FullId, string Name,
        string Mode, decimal Smr, decimal Transport, decimal Materials,
        decimal? ContractTarget, bool SignedStageExists, bool IsRest, bool Locked)
    {
        public bool Independent => SignedStageExists || ContractTarget is not null;
        public bool CanEdit => !IsRest && !Locked && ContractTarget is null;
    }

    public sealed record StageSystemMoney(long Id, string Name, decimal Amount);
    internal sealed record StageSystemMoneyOriginal(long Id, string Name, SqlWriteValue Amount, long? SourceSystemId = null)
    {
        internal StageSystemMoney Presentation => new(Id, Name,
            Amount.Value is double value ? Money.FromDouble(value) : 0m);
    }

    private static decimal Amount(System.Data.Common.DbDataReader reader, int field) =>
        reader.IsDBNull(field) ? 0m :
        Money.FromDouble(Convert.ToDouble(reader.GetValue(field), CultureInfo.InvariantCulture));

    private static bool HasSignedStage(SqlConnection conn, SqlTransaction tx, long fullId)
    {
        using var check = new SqlCommand(
            "SELECT TOP(1) 1 FROM dbo.contracts WHERE stage_of=@full " +
            "AND ISNULL(stage_rest,0)=0 AND stage_sum IS NOT NULL", conn, tx);
        check.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        return check.ExecuteScalar() is not null;
    }

    public static StageMoneyInfo ReadStageMoney(string connectionString, long stageId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return ReadStageMoney(conn, stageId);
    }

    /// <summary>Reuse the caller's guarded connection; owns only its read transaction.</summary>
    public static StageMoneyInfo ReadStageMoney(SqlConnection conn, long stageId)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        var result = ReadStageMoneyCore(conn, tx, stageId);
        tx.Commit();
        return result;
    }

    // Shared presentation, with the caller's Snapshot for scoped dialogs.
    internal static StageMoneyInfo ReadStageMoneyCore(SqlConnection conn, SqlTransaction tx, long stageId,
        CancellationToken token = default, decimal? exactMaterials = null)
    {
        token.ThrowIfCancellationRequested();
        long fullId;
        bool rest, locked;
        string name, mode;
        decimal smr, transport, smrPercent;
        decimal? target;
        bool? signedInSnapshot = null;
        var snapshot = tx.IsolationLevel == IsolationLevel.Snapshot;
        // The same parent and sibling version is already guaranteed by
        // Snapshot. Fold the sibling existence check into the header read.
        // Leave the legacy ReadCommitted and mutation routes unchanged.
        using (var read = new SqlCommand(
            "SELECT stage_of,stage_rest,locked,name,smr_mode,smr_amount,transport_amount,stage_sum,smr_percent" +
            (snapshot ? ",CASE WHEN EXISTS (SELECT 1 FROM dbo.contracts sibling WHERE sibling.stage_of=s.stage_of " +
                "AND ISNULL(sibling.stage_rest,0)=0 AND sibling.stage_sum IS NOT NULL) THEN 1 ELSE 0 END" : "") +
            " FROM dbo.contracts s WHERE id=@stage", conn, tx))
        {
            read.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
            using var cancellation = SqlReadCancellation.Register(read, token);
            using var r = read.ExecuteReader();
            if (!r.Read() || r.IsDBNull(0))
                throw new InvalidOperationException("Этап больше не существует.");
            fullId = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
            rest = !r.IsDBNull(1) && SqlFlag.Read(r, 1);
            locked = !r.IsDBNull(2) && SqlFlag.Read(r, 2);
            name = r.IsDBNull(3) ? "" : r.GetString(3);
            mode = r.IsDBNull(4) ? "" : r.GetString(4);
            smr = Amount(r, 5);
            transport = Amount(r, 6);
            target = r.IsDBNull(7) ? null : Amount(r, 7);
            smrPercent = Amount(r, 8);
            if (snapshot) signedInSnapshot = r.GetInt32(9) == 1;
            if (r.Read() || r.NextResult()) throw new InvalidDataException("Неоднозначные реквизиты этапа.");
        }
        token.ThrowIfCancellationRequested();
        var materials = exactMaterials ?? MaterialsOf(conn, tx, stageId);
        if (mode == "percent")
            smr = Money.Round2(materials * smrPercent / 100m);
        else if (mode is "pos" or "systems")
        {
            smr = ReadStageSmrMany(conn, tx, [(stageId, mode)])[stageId];
            if (mode == "pos") smr = Money.Round2(smr);
        }
        var signed = signedInSnapshot ?? HasSignedStage(conn, tx, fullId);
        token.ThrowIfCancellationRequested();
        return new StageMoneyInfo(stageId, fullId, name, mode,
            smr, transport, materials, target, signed, rest, locked);
    }

    /// <summary>
    /// Set the contractual target once; a non-null target then freezes the
    /// contractual stage. When any stage is signed, SMR/transport belong to
    /// the stage rather than being redistributed from the full КП.
    /// </summary>
    public static void SaveStageMoney(string connectionString, long fullId, long stageId,
        decimal smr, decimal transport, decimal? target, string expectedRevision,
        CellWriteBaseline? documentBaseline = null, bool writeSmr = true, bool writeTransport = true)
    {
        if (smr < 0m || transport < 0m || smr > NumberText.MaxNumber ||
            transport > NumberText.MaxNumber ||
            target is < 0m || target > NumberText.MaxNumber)
            throw new ArgumentOutOfRangeException(nameof(smr), "Недопустимые денежные значения.");

        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckStageRevision(conn, tx, fullId, expectedRevision, documentBaseline);
        SaveStageMoneyCore(conn, tx, fullId, stageId, smr, transport, target, writeSmr, writeTransport);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
    }

    internal static IReadOnlyList<ParentMoneyPart>? SaveStageMoneyCore(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, decimal smr, decimal transport, decimal? target,
        bool writeSmr = true, bool writeTransport = true)
    {
        RequireEditableStage(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Target);
        var independent = HasSignedStage(conn, tx, fullId) || target is not null;
        using (var update = new SqlCommand(
            "UPDATE dbo.contracts SET stage_sum=@target, " +
            "smr_mode=CASE WHEN @own=1 AND smr_mode<>N'systems' THEN N'sum' ELSE smr_mode END, " +
            "smr_amount=CASE WHEN @setSmr=1 THEN @smr ELSE smr_amount END, " +
            "transport_amount=CASE WHEN @setTr=1 THEN @tr ELSE transport_amount END " +
            "WHERE id=@stage AND stage_of=@full", conn, tx))
        {
            update.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
            update.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            update.Parameters.Add("@target", SqlDbType.Float).Value =
                target is null ? DBNull.Value : (object)(double)target.Value;
            update.Parameters.Add("@own", SqlDbType.Bit).Value = independent;
            update.Parameters.Add("@setSmr", SqlDbType.Bit).Value = independent && writeSmr;
            update.Parameters.Add("@setTr", SqlDbType.Bit).Value = independent && writeTransport;
            update.Parameters.Add("@smr", SqlDbType.Float).Value = (double)Money.Round2(smr);
            update.Parameters.Add("@tr", SqlDbType.Float).Value = (double)Money.Round2(transport);
            if (SqlDmlCount.Execute(update) != 1)
                throw new InvalidOperationException("Этап больше не существует.");
        }
        if (!independent) RefreshMoney(conn, tx, fullId, stageId);
        return SyncParentMoney(conn, tx, fullId);
    }

    public static IReadOnlyList<StageSystemMoney> ReadStageSystems(string connectionString,
        long stageId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return ReadStageSystems(conn, stageId);
    }

    /// <summary>Read system amounts on the caller's guarded connection.</summary>
    public static IReadOnlyList<StageSystemMoney> ReadStageSystems(SqlConnection conn,
        long stageId) =>
        ReadNativeStageSystems(conn, null, stageId).Select(row => row.Presentation).ToArray();

    // Preserve native NULL, names and the actual dialog ordering in one read.
    internal static IReadOnlyList<StageSystemMoneyOriginal> ReadNativeStageSystems(SqlConnection conn,
        SqlTransaction? tx, long stageId, CancellationToken token = default, int limit = int.MaxValue)
    {
        var list = new List<StageSystemMoneyOriginal>();
        // The legacy dialog keeps its original projection. The scoped transaction
        // also witnesses the exact source used by the existing allocation policy.
        using var cmd = new SqlCommand(tx is null
            ? "SELECT id,name,smr_amount FROM dbo.systems WHERE contract_id=@stage ORDER BY [order],id"
            : "SELECT id,name,smr_amount,stage_sys_src FROM dbo.systems WHERE contract_id=@stage ORDER BY [order],id", conn, tx);
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            if (list.Count >= limit)
                throw new SqlWriteDependencyException("Слишком много систем этапа.");
            list.Add(new(SqlInteger.ReadInt64(r, 0), r.IsDBNull(1) ? "" : r.GetString(1),
                SqlWriteValue.From(r.IsDBNull(2) ? null : (object)r.GetDouble(2)),
                tx is null || r.IsDBNull(3) ? null : SqlInteger.ReadInt64(r, 3)));
        }
        token.ThrowIfCancellationRequested();
        return list.AsReadOnly();
    }

    public static void SaveStageSystems(string connectionString, long fullId, long stageId,
        IReadOnlyDictionary<long, decimal> amounts, string expectedRevision,
        CellWriteBaseline? documentBaseline = null, IReadOnlySet<long>? changedIds = null)
    {
        if (amounts.Count == 0 || amounts.Any(x => x.Key <= 0 || x.Value < 0m ||
                                                  x.Value > NumberText.MaxNumber))
            throw new ArgumentException("Некорректный список систем или сумм.");

        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckStageRevision(conn, tx, fullId, expectedRevision, documentBaseline);
        SaveStageSystemsCore(conn, tx, fullId, stageId, amounts, changedIds);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
    }

    internal static IReadOnlyList<ParentMoneyPart>? SaveStageSystemsCore(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, IReadOnlyDictionary<long, decimal> amounts, IReadOnlySet<long>? changedIds = null)
    {
        RequireEditableStage(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Quantity);
        if (!HasSignedStage(conn, tx, fullId))
            throw new InvalidOperationException(
                "Сначала укажите сумму по договору одного из этапов.");

        var actual = new List<(long Id, SqlWriteValue Amount)>();
        using (var list = new SqlCommand(
            "SELECT id,smr_amount FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE contract_id=@stage",
            conn, tx))
        {
            list.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
            using var r = list.ExecuteReader();
            while (r.Read())
                actual.Add((SqlInteger.ReadInt64(r, 0), SqlWriteValue.From(r.IsDBNull(1) ? null : (object)r.GetDouble(1))));
        }
        var plan = PlanStageSystemMoney(actual, amounts, changedIds);
        WriteStageSystemAmounts(conn, tx, stageId, plan.Writes);
        using (var update = new SqlCommand(
            "UPDATE dbo.contracts SET smr_mode=N'systems',smr_amount=@total WHERE id=@id AND stage_of=@full",
            conn, tx))
        {
            update.Parameters.Add("@total", SqlDbType.Float).Value = (double)plan.HeaderTotal;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
            update.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            if (SqlDmlCount.Execute(update) != 1)
                throw new DBConcurrencyException("Этап изменил принадлежность.");
        }
        return SyncParentMoney(conn, tx, fullId);
    }

    internal sealed record StageSystemMoneyPlan(Dictionary<long, SqlWriteValue> Terminal,
        Dictionary<long, decimal> Writes, decimal HeaderTotal);

    // Keep the existing stage-header sum of individual kopeck amounts. The
    // parent's systems contribution is a different calculation, over native FLOATs.
    internal static StageSystemMoneyPlan PlanStageSystemMoney(IEnumerable<(long Id, SqlWriteValue Amount)> original,
        IReadOnlyDictionary<long, decimal> amounts, IReadOnlySet<long>? changedIds)
    {
        var terminal = new Dictionary<long, SqlWriteValue>();
        var writes = new Dictionary<long, decimal>();
        decimal total = 0m;
        foreach (var (id, native) in original)
        {
            if (!amounts.TryGetValue(id, out var input) || input is < 0m or > NumberText.MaxNumber)
                throw new DBConcurrencyException("Состав систем или суммы этапа изменились. Обновите окно.");
            if (changedIds is null || changedIds.Contains(id))
            {
                var wanted = Money.Round2(input);
                writes.Add(id, wanted);
                terminal.Add(id, SqlWriteValue.From((double)wanted));
                total += wanted;
            }
            else
            {
                terminal.Add(id, native);
                total += native.Value is double d ? Money.Round2(Money.FromDouble(d)) : 0m;
            }
        }
        if (terminal.Count == 0 || terminal.Count != amounts.Count ||
            changedIds is not null && writes.Count != changedIds.Count)
            throw new DBConcurrencyException("Состав систем этапа изменился. Обновите окно.");
        return new(terminal, writes, Money.Round2(total));
    }

    // Own receipt inverse of independent stage money. Preserve SQL-native
    // NULL/FLOAT and the prior mode instead of re-entering rounded UI values.
    // The adapter verifies the full native membership before DML and all
    // desired values plus canonical parent money afterwards.
    internal static IReadOnlyList<ParentMoneyPart>? RestoreStageMoneyCore(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, SqlStageTargetCommand.StageMoney wanted,
        IReadOnlyDictionary<long, SqlWriteValue>? systems, bool restorePercent = false,
        SqlSectionIdentity? articleOwner = null)
    {
        // The article caller has already proved the exact legal parent/group
        // under its shared transaction and fences. Lifecycle callers retain
        // the original KP-only target policy.
        if (articleOwner is null) RequireEditableStage(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Target);
        else if (articleOwner.ContractId != stageId || articleOwner.StageOf != fullId || articleOwner.Locked ||
            !articleOwner.Schema32Fixture || articleOwner.ParentKind is not ("kp" or "main" or "dop"))
            throw new SqlWriteDependencyException("Нет подтверждённого юридического владельца статьи этапа.");
        if (!HasSignedStage(conn, tx, fullId) || wanted.Id != stageId ||
            wanted.Target.Value is not null || wanted.Mode.Value is not ("sum" or "pos" or "percent" or "systems"))
            throw new SqlWriteDependencyException("Изменился независимый денежный режим этапа.");
        if (systems is not null)
            WriteNativeStageSystemAmounts(conn, tx, stageId, systems.Select(entry =>
                new KeyValuePair<long, double?>(entry.Key, (double?)entry.Value.Value)));
        using var update = new SqlCommand(
            "UPDATE dbo.contracts SET smr_mode=@mode,smr_amount=@smr,transport_amount=@tr" +
            (restorePercent ? ",smr_percent=@percent" : "") +
            " WHERE id=@id AND stage_of=@full AND stage_sum IS NULL AND locked=0 AND stage_rest=0;", conn, tx);
        if (restorePercent)
            update.Parameters.Add("@percent", SqlDbType.Float).Value = wanted.Percent.Value ?? DBNull.Value;
        update.Parameters.Add("@mode", SqlDbType.NVarChar, 16).Value = wanted.Mode.Value!;
        update.Parameters.Add("@smr", SqlDbType.Float).Value = wanted.Smr.Value ?? DBNull.Value;
        update.Parameters.Add("@tr", SqlDbType.Float).Value = wanted.Transport.Value ?? DBNull.Value;
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = stageId;
        update.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        if (SqlDmlCount.Execute(update) != 1)
            throw new DBConcurrencyException("Этап изменил принадлежность.");
        return SyncParentMoney(conn, tx, fullId);
    }
}
