using System.Collections.Frozen;
using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Projection adapter only: no dispatcher, queue, polling loop or
/// independent watermark. Exact financial view plus a bounded editable plain
/// root selection from the same owned Snapshot. Procurement roots remain
/// read-only in this candidate; no grouped or component editing.</summary>
internal static class SqlOwnedFinancialCells
{
    internal sealed record Bootstrap(SqlFinancialArticleSnapshot Snapshot,
        FrozenDictionary<long, SqlPositionFeedFields> Selection, SqlScopedNumericCell[] Cells);
    internal sealed record Refresh(SqlFinancialArticleRefresh Financial, SqlScopedNumericCell[] Cells);

    internal static Task<Bootstrap> CaptureAsync(string cs, string nonce, int contractId,
        IEnumerable<long> selectedRows, SqlPositionFeedFields fields, CancellationToken token)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        ArgumentNullException.ThrowIfNull(selectedRows);
        if (contractId <= 0 || fields == 0 || (fields & ~SqlPositionFeedFields.Numeric) != 0)
            throw new ArgumentException("Exact direct financial numeric selection required.");
        var ids = selectedRows.Take(SqlNoteWriteBatchAdapter.MaxPositions + 1).ToArray();
        if (ids.Length is < 1 or > SqlNoteWriteBatchAdapter.MaxPositions ||
            ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("One to 32 distinct displayed editable roots required.");
        var selection = ids.ToFrozenDictionary(id => id, _ => fields);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var snapshot = SqlFinancialArticleSnapshot.CaptureOwnedSchema32InSnapshot(conn, tx, nonce, contractId, ct);
            if (selection.Keys.Any(id => snapshot.View.FinancialRows?.Contains(id) != true ||
                snapshot.View.FinancialProcurementsByRow?.ContainsKey(id) == true))
                throw new SqlWriteDependencyException("Editable selection must be plain displayed financial roots.");
            return new Bootstrap(snapshot, selection, Read(conn, tx, snapshot, selection, ct));
        }, token);
    }

    internal static Task<Refresh> ReadNextAsync(string cs, string nonce, SqlFinancialArticleSnapshot snapshot,
        FrozenDictionary<long, SqlPositionFeedFields> selection, SqlNoteFeedReadTicket ticket, CancellationToken token) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var refresh = snapshot.ReadNextOwnedSchema32InSnapshot(conn, tx, nonce, ticket, ct);
            if (refresh.Next is null || refresh.Readback.State != SqlNoteFeedRefreshState.Ready)
                return new Refresh(refresh, []);
            var changed = ChangedCells(ticket, refresh.Readback.Page, selection, ct);
            if (changed is null)
                return Refused(SqlNoteFeedRefreshState.DeferredPendingInput, "PendingFinancialFormula");
            try
            {
                return new Refresh(refresh, Read(conn, tx, refresh.Next, changed, ct));
            }
            catch (SqlWriteDependencyException)
            {
                return Refused(SqlNoteFeedRefreshState.RequiresResync, "FinancialEditableScopeChanged");
            }

            Refresh Refused(SqlNoteFeedRefreshState state, string reason) =>
                new(new SqlFinancialArticleRefresh(new(ticket, refresh.Readback.Page, state, [], reason), null), []);
        }, token);

    // Financial amount planning intentionally skips formula-only notifications.
    // The editable projection must still observe those keys, without advancing
    // past an active editor or inventing a second cursor.
    internal static Dictionary<long, SqlPositionFeedFields>? ChangedCells(SqlNoteFeedReadTicket ticket,
        SqlWriteFeedPage page, IReadOnlyDictionary<long, SqlPositionFeedFields> selection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var changed = new Dictionary<long, SqlPositionFeedFields>();
        foreach (var notification in page.Notifications)
        {
            token.ThrowIfCancellationRequested();
            foreach (var target in notification.Targets)
            {
                if (target.Entity != SqlWriteEntity.Position || !selection.TryGetValue(target.Id, out var fields)) continue;
                var group = SqlPositionFeedProjection.GroupFor(target.Field) & fields;
                if (group == 0) continue;
                if (ticket.Pending.Contains((target.Id, group))) return null;
                changed[target.Id] = changed.GetValueOrDefault(target.Id) | group;
            }
        }
        return changed;
    }

    private static SqlScopedNumericCell[] Read(SqlConnection conn, SqlTransaction tx,
        SqlFinancialArticleSnapshot snapshot, IReadOnlyDictionary<long, SqlPositionFeedFields> fields, CancellationToken token)
    {
        if (fields.Count == 0) return [];
        var targets = fields.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)).ToArray();
        var result = SqlPositionFeedProjection.Read(conn, tx, snapshot.View.ContractId, targets, token, schema32Fixture: true);
        var expected = fields.Sum(p => System.Numerics.BitOperations.PopCount((uint)p.Value));
        if (result.Notes.Count != 0 || result.Numbers.Count != expected ||
            result.Numbers.Any(n => n.ProtocolEpoch != snapshot.Cursor.ProtocolEpoch ||
                !fields.TryGetValue(n.PositionId, out var mask) ||
                (mask & SqlPositionFeedProjection.GroupFor(SqlPositionNumericPolicy.Column(n.Field))) == 0))
            throw new SqlWriteDependencyException("Financial editable projection or epoch changed.");
        return result.Numbers.Select(SqlScopedNumericCell.From).ToArray();
    }
}
