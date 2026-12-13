using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Atomic stage-mode bulk operations. The UI may preview the batch, but
/// the server rebuilds and compares the entire selected snapshot under one
/// SERIALIZABLE transaction before any row is changed.
/// </summary>
public static partial class SqlServerStages
{
    public sealed record StageBatchResult(bool Saved, int Positions, int Changes,
        string? Error, string Revision)
    {
        public static StageBatchResult Fail(string error, string revision) =>
            new(false, 0, 0, error, revision);
    }

    public static StageBatchResult ChangeSelected(string connectionString,
        long fullId, long? targetStageId, StageBatchPlanner.Action action,
        IReadOnlyCollection<long> positionIds, IReadOnlyList<long> expectedStageIds,
        IReadOnlyCollection<StageBatchPlanner.Snapshot> expectedRows,
        string expectedRevision)
    {
        if (StageAllocationCommandPolicy.BatchInputError(fullId, targetStageId, action,
                positionIds, expectedStageIds, expectedRows) is { } inputError)
            return StageBatchResult.Fail(inputError, expectedRevision);

        // This new multi-row write is intentionally pilot-gated pending live
        // acceptance. No production SQL connection is even opened here.
        string database;
        try { database = new SqlConnectionStringBuilder(connectionString).InitialCatalog; }
        catch (ArgumentException)
        {
            return StageBatchResult.Fail("Некорректная строка SQL Server.", expectedRevision);
        }
        if (!database.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
            return StageBatchResult.Fail(
                "Массовое распределение пока разрешено только в тестовой базе GmcSmetaPilot_*.",
                expectedRevision);

        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null)
            return StageBatchResult.Fail("Не найдена ревизия meta.rev.", expectedRevision);
        if (!string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return StageBatchResult.Fail(
                "КП изменилось в другом окне. Обнови смету и повтори.", rev);

        var mutation = ChangeSelectedCore(conn, tx, fullId, targetStageId, action,
            positionIds, expectedStageIds, expectedRows);
        if (mutation.Error is { } error)
            return StageBatchResult.Fail(error, rev);

        var nextRevision = mutation.Changes == 0 ? rev : SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new StageBatchResult(true, mutation.Positions, mutation.Changes, null, nextRevision);
    }

    // Existing allocation algorithm separated from legacy revision/commit.
    // Private until complete scoped dependency and receipt coverage is proven.
    private static (int Positions, int Changes, string? Error) ChangeSelectedCore(
        SqlConnection conn, SqlTransaction tx, long fullId, long? targetStageId,
        StageBatchPlanner.Action action, IReadOnlyCollection<long> positionIds,
        IReadOnlyList<long> expectedStageIds, IReadOnlyCollection<StageBatchPlanner.Snapshot> expectedRows)
    {
        // Lock and validate the whole source document, not just its visible
        // row IDs. No stage allocations from another full KP are permitted.
        using (var check = new SqlCommand(
            "SELECT stage_of,kind FROM dbo.contracts WITH (HOLDLOCK) WHERE id=@full",
            conn, tx))
        {
            check.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            using var r = check.ExecuteReader();
            if (!r.Read() || !r.IsDBNull(0) || r.IsDBNull(1) ||
                !string.Equals(r.GetString(1), "kp", StringComparison.OrdinalIgnoreCase))
                return (0, 0, "Это не полное КП. Распределение отменено.");
        }

        var (stages, table) = StageTable(conn, fullId, tx);
        if (!stages.Select(x => x.Id).SequenceEqual(expectedStageIds))
            return (0, 0, "Состав или порядок этапов изменился. Обнови смету.");

        var snapshots = table.Select(row => new StageBatchPlanner.Snapshot(
            row.SrcId, row.Qty, row.Rest, row.PerStage)).ToArray();
        if (!StageBatchPlanner.Matches(expectedRows, snapshots, positionIds, stages.Count))
            return (0, 0, "Количество в одной из выделенных строк изменилось. Обнови смету.");

        var targetIndex = action == StageBatchPlanner.Action.PutRemaining
            ? stages.FindIndex(stage => stage.Id == targetStageId) : -1;
        if (action == StageBatchPlanner.Action.PutRemaining && targetIndex < 0)
            return (0, 0, "Выбранный этап больше не существует.");

        var changes = StageBatchPlanner.Plan(snapshots, positionIds, stages.Count,
            action, targetIndex);
        if (changes.Count == 0)
            return (0, 0, null);

        var touchedStages = changes.Select(x => x.StageIndex).Distinct().ToArray();
        foreach (var index in touchedStages)
            if (StageWriteProblem(conn, tx, fullId, stages[index].Id) is { } problem)
                return (0, 0, problem + " Массовая операция отменена целиком.");

        var byId = table.ToDictionary(x => x.SrcId);
        var objectId = ObjectOfContract(conn, tx, fullId);
        var existing = changes.GroupBy(change => change.StageIndex).ToDictionary(group => group.Key,
            group => StageExistingRowReader.ReadStage(conn, tx, stages[group.Key].Id,
                group.Select(change => change.PositionId)));
        var audit = new List<(long Id, string Details)>(250);

        foreach (var change in changes)
        {
            var stage = stages[change.StageIndex];
            var row = byId[change.PositionId];
            existing[change.StageIndex].TryGetValue(change.PositionId, out var current);
            SetQtyCore(conn, tx, stage.Id, fullId, row, change.After, current?.Id);
            audit.Add((change.PositionId,
                $"Массовое распределение: {stage.Name} / " +
                $"{row.Name[..Math.Min(row.Name.Length, 70)]}: " +
                $"{change.Before.ToString("0.######", CultureInfo.InvariantCulture)} → " +
                $"{change.After.ToString("0.######", CultureInfo.InvariantCulture)}"));
            if (audit.Count == 250)
            {
                SqlServerDatabase.LogPositionChanges(conn, tx, fullId, objectId, "edit", audit);
                audit.Clear();
            }
        }
        if (audit.Count != 0)
            SqlServerDatabase.LogPositionChanges(conn, tx, fullId, objectId, "edit", audit);

        RefreshAllocationMoneyAndRest(conn, tx, fullId, touchedStages.Select(index => stages[index].Id));
        return (changes.Select(x => x.PositionId).Distinct().Count(), changes.Count, null);
    }
}
