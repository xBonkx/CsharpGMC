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
    public IReadOnlyList<SqlPurchasePriceOriginal> PurchasePrices { get; }
    public IReadOnlyList<SqlPurchasePriceOriginal> NumericOriginals { get; }
    public IReadOnlyList<SqlProcurementFieldOriginal> ProcurementOriginals { get; }
    public string? Reason { get; }
    public SqlTotalsArticleOriginal? ArticleOriginal { get; }
    public SqlPositionFeedFields ArticleFields { get; }

    internal SqlNoteFeedRefreshResult(SqlNoteFeedReadTicket ticket, SqlWriteFeedPage page,
        SqlNoteFeedRefreshState state, IReadOnlyList<SqlNoteWriteBaseline> originals, string? reason = null,
        IReadOnlyList<SqlPurchasePriceOriginal>? numericOriginals = null,
        IReadOnlyList<SqlProcurementFieldOriginal>? procurementOriginals = null,
        SqlTotalsArticleOriginal? articleOriginal = null, SqlPositionFeedFields articleFields = 0)
    {
        Ticket = ticket; Page = page; State = state; Originals = originals; Reason = reason;
        NumericOriginals = numericOriginals ?? [];
        ProcurementOriginals = procurementOriginals ?? [];
        ArticleOriginal = articleOriginal; ArticleFields = articleFields;
        PurchasePrices = NumericOriginals.Count == 0 ? [] :
            Array.AsReadOnly(NumericOriginals.Where(o => o.Field == SqlPositionNumericField.PurchasePrice).ToArray());
    }
}

internal sealed record SqlNoteFeedPlan(SqlNoteFeedRefreshState State, long[] Positions, string? Reason = null)
{
    internal (long Id, SqlPositionFeedFields Fields)[] Targets { get; init; } = [];
    internal (long Id, SqlPositionFeedFields Fields)[] ProcurementTargets { get; init; } = [];
    internal SqlPositionFeedFields ArticleFields { get; init; }
    internal long[] PurchasePositions => Targets.Where(t => (t.Fields & SqlPositionFeedFields.PurchasePrice) != 0)
        .Select(t => t.Id).ToArray();
}

/// <summary>
/// Candidate read-only position refresh. One caller-owned Snapshot for the feed and targeted originals.
/// Invoke off the UI thread; never publish before successful transaction completion.
/// Supports plain note and numeric field projections only, not aggregate views. Unknown fields require bootstrap.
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
        return SqlFeedSnapshot.RunAsync(connectionString,
            (connection, transaction, ct) => Read(connection, transaction, ticket, pageSize, ct), token);
    }

    public static SqlNoteFeedRefreshResult Read(SqlConnection connection, SqlTransaction transaction,
        SqlNoteFeedReadTicket ticket, int pageSize = 64, CancellationToken token = default,
        bool requireCompleteGuardCoverage = false)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        token.ThrowIfCancellationRequested();
        if (ticket.View.FinancialRows is not null)
            throw new InvalidOperationException("Financial row tickets require the complete financial snapshot reader.");
        // Feed validates Snapshot, connection and Pilot scope, including on an empty page.
        var page = SqlWriteNotificationFeed.Read(connection, transaction, ticket.Cursor, pageSize, token, requireCompleteGuardCoverage);
        return ReadFromPage(connection, transaction, ticket, page, token);
    }

    // Separate owned schema32 entry; reuse the existing feed and publication
    // ticket. No procurement/aggregate projection or ordinary WPF fallback.
    internal static Task<SqlNoteFeedRefreshResult> ReadOwnedSchema32Async(string connectionString,
        string nonce, SqlNoteFeedReadTicket ticket, CancellationToken token = default, int pageSize = 64)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (ticket.View.Fields == 0 || (ticket.View.Fields & ~SqlPositionFeedFields.All) != 0 ||
            ticket.View.FinancialRows is not null || ticket.View.ProcurementPositions is not null || ticket.View.Positions.Count == 0)
            throw new ArgumentException("Exact schema32 plain position view required.", nameof(ticket));
        if (pageSize is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(pageSize));
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            if (!SqlFeedSnapshot.IsSchema32PositionAdmitted(conn, tx, ticket.View.Fields, ct))
                return new SqlNoteFeedRefreshResult(ticket, new(ticket.Cursor, [], reason: "Schema32PositionAdmissionChanged"),
                    SqlNoteFeedRefreshState.RequiresResync, [], "Schema32PositionAdmissionChanged");
            var page = SqlWriteNotificationFeed.Read(conn, tx, ticket.Cursor, pageSize, ct, requireCompleteGuardCoverage: true);
            // Only direct logical position targets are admitted. A raw map
            // or any unsupported entity is not an authoritative notification.
            if (page.Notifications.Any(n => n.Targets.Any(t => t.Entity != SqlWriteEntity.Position ||
                t.Field == "formulas" || SqlPositionFeedProjection.GroupFor(t.Field) == 0)))
                return new SqlNoteFeedRefreshResult(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], "UnsupportedSchema32Notification");
            var plan = Plan(ticket, page, ct);
            if (plan.State != SqlNoteFeedRefreshState.Ready)
                return new SqlNoteFeedRefreshResult(ticket, page, plan.State, [], plan.Reason);
            if (plan.Targets.Length == 0)
                return new SqlNoteFeedRefreshResult(ticket, page, SqlNoteFeedRefreshState.Ready, []);
            try
            {
                var projection = SqlPositionFeedProjection.Read(conn, tx, ticket.View.ContractId,
                    plan.Targets, ct, schema32Fixture: true);
                if (projection.Notes.Any(o => o.ProtocolEpoch != ticket.Cursor.ProtocolEpoch) ||
                    projection.Numbers.Any(o => o.ProtocolEpoch != ticket.Cursor.ProtocolEpoch))
                    return new SqlNoteFeedRefreshResult(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], "OriginalEpochChanged");
                return new SqlNoteFeedRefreshResult(ticket, page, SqlNoteFeedRefreshState.Ready,
                    projection.Notes, numericOriginals: projection.Numbers);
            }
            catch (SqlWriteDependencyException)
            {
                return new SqlNoteFeedRefreshResult(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], "OriginalScopeChanged");
            }
        }, token);
    }

    // Only internal callers with a page read in THIS active Snapshot may
    // reuse the plan/projection path. Never accept externally supplied pages.
    internal static SqlNoteFeedRefreshResult ReadFromPage(SqlConnection connection, SqlTransaction transaction,
        SqlNoteFeedReadTicket ticket, SqlWriteFeedPage page, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(connection, transaction);
        token.ThrowIfCancellationRequested();
        var plan = Plan(ticket, page, token);
        if (plan.State != SqlNoteFeedRefreshState.Ready)
            return new(ticket, page, plan.State, [], plan.Reason);
        if (plan.Targets.Length == 0 && plan.ProcurementTargets.Length == 0 && plan.ArticleFields == 0)
            return new(ticket, page, SqlNoteFeedRefreshState.Ready, []);
        try
        {
            if (plan.ArticleFields != 0)
            {
                var articles = SqlTotalsArticleOriginal.Capture(connection, transaction, ticket.View.ContractId, token);
                if (articles.ProtocolEpoch != ticket.Cursor.ProtocolEpoch)
                    return new(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], "OriginalEpochChanged");
                return new(ticket, page, SqlNoteFeedRefreshState.Ready, [], articleOriginal: articles, articleFields: plan.ArticleFields);
            }
            if (plan.ProcurementTargets.Length != 0)
            {
                var procurement = SqlProcurementFeedProjection.Read(connection, transaction, ticket.View, plan.ProcurementTargets, token);
                token.ThrowIfCancellationRequested();
                if (procurement.Any(o => o.ProtocolEpoch != ticket.Cursor.ProtocolEpoch))
                    return new(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], "OriginalEpochChanged");
                return new(ticket, page, SqlNoteFeedRefreshState.Ready, [], procurementOriginals: procurement);
            }
            var projection = SqlPositionFeedProjection.Read(connection, transaction, ticket.View.ContractId, plan.Targets, token);
            token.ThrowIfCancellationRequested();
            if (projection.Notes.Any(o => o.ProtocolEpoch != ticket.Cursor.ProtocolEpoch) ||
                projection.Numbers.Any(o => o.ProtocolEpoch != ticket.Cursor.ProtocolEpoch))
                return new(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], "OriginalEpochChanged");
            return new(ticket, page, SqlNoteFeedRefreshState.Ready, projection.Notes, numericOriginals: projection.Numbers);
        }
        catch (SqlWriteDependencyException)
        {
            return new(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], "OriginalScopeChanged");
        }
    }

    internal static SqlNoteFeedPlan Plan(SqlNoteFeedReadTicket ticket, SqlWriteFeedPage page, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (page.RequiresResync) return new(SqlNoteFeedRefreshState.RequiresResync, [], page.Reason);
        if (ticket.View.IsTotalsArticles) return SqlTotalsArticleFeed.Plan(ticket, page, token);
        var targets = new Dictionary<long, SqlPositionFeedFields>();
        var procurements = new Dictionary<long, SqlPositionFeedFields>();
        var count = 0;
        var overlaps = false;
        var oversized = false;
        foreach (var notification in page.Notifications)
        {
            token.ThrowIfCancellationRequested();
            if (notification.ProtocolEpoch != ticket.Cursor.ProtocolEpoch)
                return new(SqlNoteFeedRefreshState.RequiresResync, [], "NotificationEpochChanged");
            foreach (var target in notification.Targets)
            {
                // Only known independent field groups can be ignored outside a
                // narrow projection. Unknown structural/aggregate targets fail closed.
                SqlPositionFeedFields fields;
                long positionId;
                Dictionary<long, SqlPositionFeedFields> destination;
                IReadOnlyList<SqlPositionFeedFields> groups;
                // Internal direct contract costs do not change these narrow row originals.
                if (target.Entity == SqlWriteEntity.Contract &&
                    (SqlTotalsArticleFeed.GroupFor(target.Field) & SqlPositionFeedFields.TotalsArticles) != 0)
                    continue;
                if (target.Entity == SqlWriteEntity.Procurement && ticket.View.ProcurementPositions is { } map)
                {
                    fields = SqlProcurementFeedProjection.GroupFor(target.Field);
                    if (fields == 0) return new(SqlNoteFeedRefreshState.RequiresResync, [], "UnsupportedNotificationScope");
                    if (!map.TryGetValue(target.Id, out positionId)) continue;
                    destination = procurements;
                    groups = SqlProcurementFeedProjection.FieldGroups;
                }
                else if (target.Entity == SqlWriteEntity.Position)
                {
                    fields = SqlPositionFeedProjection.GroupFor(target.Field);
                    if (fields == 0) return new(SqlNoteFeedRefreshState.RequiresResync, [], "UnsupportedNotificationScope");
                    positionId = target.Id;
                    destination = targets;
                    groups = SqlPositionFeedProjection.FieldGroups;
                }
                else return new(SqlNoteFeedRefreshState.RequiresResync, [], "UnsupportedNotificationScope");
                fields &= ticket.View.Fields;
                if (fields == 0 || !ticket.View.Positions.Contains(positionId)) continue;
                foreach (var field in groups)
                {
                    if ((fields & field) == 0) continue;
                    if (ticket.Pending.Contains((positionId, field))) overlaps = true;
                    if (oversized) continue;
                    destination.TryGetValue(target.Id, out var existing);
                    if ((existing & field) != 0) continue;
                    destination[target.Id] = existing | field;
                    oversized = ++count > SqlNoteWriteBaseline.MaxRefreshPositions;
                }
            }
        }
        // Never skip an overlapping edit by advancing its page cursor. The first
        // integration deliberately defers the entire mixed page, not the writer.
        if (overlaps) return new(SqlNoteFeedRefreshState.DeferredPendingInput, [], "PendingPositionInput");
        if (oversized)
            return page.Notifications.Count > 1
                ? new(SqlNoteFeedRefreshState.ReducePageSize, [], "RefreshTargetBudget")
                : new(SqlNoteFeedRefreshState.RequiresResync, [], "SingleOperationExceedsRefreshBudget");
        var ordered = targets.OrderBy(p => p.Key).Select(p => (Id: p.Key, Fields: p.Value)).ToArray();
        return new(SqlNoteFeedRefreshState.Ready,
            ordered.Where(t => (t.Fields & SqlPositionFeedFields.Note) != 0).Select(t => t.Id).ToArray())
        { Targets = ordered, ProcurementTargets = procurements.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)).ToArray() };
    }
}
