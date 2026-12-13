using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public enum SqlNoteFeedRefreshState { Ready, DeferredPendingInput, ReducePageSize, RequiresResync }

public sealed class SqlNoteFeedRefreshResult
{
    public SqlNoteFeedReadTicket Ticket { get; }
    public SqlWriteFeedPage Page { get; }
    public SqlNoteFeedRefreshState State { get; }
    public IReadOnlyList<SqlNoteWriteBaseline> Originals { get; }
    public string? Reason { get; }

    internal SqlNoteFeedRefreshResult(SqlNoteFeedReadTicket ticket, SqlWriteFeedPage page,
        SqlNoteFeedRefreshState state, IReadOnlyList<SqlNoteWriteBaseline> originals, string? reason = null)
    { Ticket = ticket; Page = page; State = state; Originals = originals; Reason = reason; }
}

internal sealed record SqlNoteFeedPlan(SqlNoteFeedRefreshState State, long[] Positions, string? Reason = null);

/// <summary>
/// Candidate read-only note refresh. One caller-owned Snapshot for the feed and targeted originals.
/// Invoke off the UI thread; never publish before successful transaction completion.
/// Only the current note-only protocol is supported. Unknown fields require a new bootstrap.
/// </summary>
public static class SqlNoteFeedReadback
{
    /// <summary>
    /// Worker entry point with guarded async open and cooperative cancellation.
    /// The current synchronous provider read stages run off UI; cancellation does
    /// not promise interruption of an already executing SQL command. The owner
    /// retains the physical slot until the returned task has completed.
    /// </summary>
    public static Task<SqlNoteFeedRefreshResult> ReadAsync(string connectionString,
        SqlNoteFeedReadTicket ticket, CancellationToken token, int pageSize = 64)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            SqlServerWorkspace.RequirePilotDatabase(connectionString);
            using var connection = await SqlServerDatabase.OpenAsync(connectionString, token).ConfigureAwait(false);
            using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Snapshot, token).ConfigureAwait(false);
            var result = Read(connection, transaction, ticket, pageSize, token);
            token.ThrowIfCancellationRequested();
            // Read-only Snapshot; do not hand a result to the UI before it has completed.
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }, token);
    }

    public static SqlNoteFeedRefreshResult Read(SqlConnection connection, SqlTransaction transaction,
        SqlNoteFeedReadTicket ticket, int pageSize = 64, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        token.ThrowIfCancellationRequested();
        // Feed validates Snapshot, connection and Pilot scope, including on an empty page.
        var page = SqlWriteNotificationFeed.Read(connection, transaction, ticket.Cursor, pageSize);
        token.ThrowIfCancellationRequested();
        var plan = Plan(ticket, page);
        if (plan.State != SqlNoteFeedRefreshState.Ready)
            return new(ticket, page, plan.State, [], plan.Reason);
        if (plan.Positions.Length == 0) return new(ticket, page, SqlNoteFeedRefreshState.Ready, []);
        try
        {
            var originals = SqlNoteWriteBaseline.ReadCurrentMany(connection, transaction,
                plan.Positions.Select(id => (ticket.View.ContractId, id)).ToArray());
            token.ThrowIfCancellationRequested();
            if (originals.Any(o => o.ProtocolEpoch != ticket.Cursor.ProtocolEpoch))
                return new(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], "OriginalEpochChanged");
            return new(ticket, page, SqlNoteFeedRefreshState.Ready, originals);
        }
        catch (SqlWriteDependencyException)
        {
            return new(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], "OriginalScopeChanged");
        }
    }

    internal static SqlNoteFeedPlan Plan(SqlNoteFeedReadTicket ticket, SqlWriteFeedPage page)
    {
        if (page.RequiresResync) return new(SqlNoteFeedRefreshState.RequiresResync, [], page.Reason);
        var positions = new HashSet<long>();
        var overlaps = false;
        var oversized = false;
        foreach (var notification in page.Notifications)
        {
            if (notification.ProtocolEpoch != ticket.Cursor.ProtocolEpoch)
                return new(SqlNoteFeedRefreshState.RequiresResync, [], "NotificationEpochChanged");
            foreach (var target in notification.Targets)
            {
                // A note-only view cannot safely infer structural/aggregate ownership from
                // future adapters. Never discard unknown addresses, even outside the view.
                if (target.Entity != SqlWriteEntity.Position || target.Field != "note")
                    return new(SqlNoteFeedRefreshState.RequiresResync, [], "UnsupportedNotificationScope");
                if (!ticket.View.Positions.Contains(target.Id)) continue;
                if (ticket.Pending.Contains(target.Id)) overlaps = true;
                // Keep memory bounded even for a large page with many unique addresses.
                if (!oversized)
                {
                    positions.Add(target.Id);
                    oversized = positions.Count > SqlNoteWriteBaseline.MaxRefreshPositions;
                }
            }
        }
        // Never skip an overlapping edit by advancing its page cursor. The first
        // integration deliberately defers the entire mixed page, not the writer.
        if (overlaps) return new(SqlNoteFeedRefreshState.DeferredPendingInput, [], "PendingNoteInput");
        if (oversized)
            return page.Notifications.Count > 1
                ? new(SqlNoteFeedRefreshState.ReducePageSize, [], "RefreshTargetBudget")
                : new(SqlNoteFeedRefreshState.RequiresResync, [], "SingleOperationExceedsRefreshBudget");
        return new(SqlNoteFeedRefreshState.Ready, positions.Order().ToArray());
    }
}
