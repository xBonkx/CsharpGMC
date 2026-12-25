using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    // One coherent projection for the existing inline stage grid and cards.
    // No meta.rev, full document Undo image or extra materialization of rows.
    internal sealed record ScopedDistribution(long FullId, string FullName, SqlWriteFeedCursor Cursor,
        IReadOnlyList<StageInfo> Stages, IReadOnlyList<StageTableRow> Rows, StageInfo? Remaining,
        IReadOnlyList<ContractTotals> Totals, string? FullMutationProblem, bool HistoryLost);

    internal static Task<ScopedDistribution> CaptureOwnedStageDistributionAsync(
        string cs, string nonce, long fullId, SqlWriteFeedCursor? displayed = null,
        CancellationToken token = default,LinkedStageClientMoney.ReadSource? linkedSource=null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed, out var minimum);
            var (name, problem) = ReadDistributionParent(conn, tx, fullId, ct);
            var (stages, rows, rest) = ReadStageDistributionCore(conn, fullId, tx, ct);
            var ids = stages.Select(stage => checked((int)stage.Id));
            if (rest is not null) ids = ids.Append(checked((int)rest.Id));
            var selected = ids.ToArray();
            var historyLost=SqlFeedSnapshot.CannotRetainHistory(cursor,displayed,minimum);
            var borrowed=!historyLost && problem is null && linkedSource is {} source && minimum<=source.Cursor.Version
                ? source.TryStageTotals(nonce,fullId,cursor,name,stages,rest,rows,ct):null;
            if(borrowed is not null)StartupTrace.Mark("estimate_scoped_stage_cards_client_money_reused");
            var totals = borrowed??Totals.ReadSelected(conn, selected, ct, tx, rehearsalSchema: 32);
            if (!totals.Select(t => t.Id).OrderBy(id => id).SequenceEqual(selected.OrderBy(id => id)))
                throw new SqlWriteDependencyException("Не получены итоги всех этапов и остатка.");
            return new ScopedDistribution(fullId, name, cursor, stages.AsReadOnly(), rows.AsReadOnly(),
                rest, totals, problem, historyLost);
        }, token);

    private static (string Name, string? Problem) ReadDistributionParent(SqlConnection conn, SqlTransaction tx, long fullId,
        CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (fullId <= 0) throw new ArgumentOutOfRangeException(nameof(fullId));
        using var cmd = new SqlCommand("""
            SELECT f.kind,f.stage_of,f.locked,o.archived,f.name FROM dbo.contracts f JOIN dbo.objects o ON o.id=f.object_id
            WHERE f.id=@full AND f.kind=N'kp' AND f.stage_of IS NULL AND f.stage_rest=0
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts s WHERE s.stage_of=f.id AND
                  (s.object_id<>f.object_id OR s.object_id IS NULL OR s.kind<>N'kp' OR s.kind IS NULL
                    OR s.base_contract_id IS NOT NULL
                    OR NOT (s.agreement_id=f.agreement_id OR (s.agreement_id IS NULL AND f.agreement_id IS NULL))
                    OR (s.agreement_id IS NULL AND f.agreement_id IS NOT NULL)
                    OR (s.agreement_id IS NOT NULL AND f.agreement_id IS NULL)));
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || reader.IsDBNull(4))
            throw new SqlWriteDependencyException("Нет полного КП или состав этапов не согласован.");
        var name = reader.GetString(4);
        var problem = FullMutationProblemFromRow(reader);
        if (reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначное полное КП.");
        token.ThrowIfCancellationRequested();
        return (name, problem);
    }
}
