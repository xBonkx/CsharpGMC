using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One coherent initial article original and cursor. Only internal
/// articles, not customer sums, computed totals, or a full document snapshot.</summary>
public sealed class SqlTotalsArticleFeed
{
    public SqlTotalsArticleOriginal Original { get; }
    public SqlNoteFeedView View { get; }
    public SqlWriteFeedCursor Cursor { get; }

    private SqlTotalsArticleFeed(SqlTotalsArticleOriginal original, SqlNoteFeedView view, SqlWriteFeedCursor cursor)
    { Original = original; View = view; Cursor = cursor; }

    internal static IReadOnlyList<SqlPositionFeedFields> FieldGroups { get; } =
        Array.AsReadOnly(new[] { SqlPositionFeedFields.PnrCost, SqlPositionFeedFields.TransportCost,
            SqlPositionFeedFields.ConsumablesCost, SqlPositionFeedFields.OtherCost, SqlPositionFeedFields.ReserveCost,
            SqlPositionFeedFields.PnrAmount, SqlPositionFeedFields.TransportAmount,
            SqlPositionFeedFields.SmrAmount, SqlPositionFeedFields.SmrPercent });

    internal static SqlPositionFeedFields GroupFor(string field) => field switch
    {
        "pnr_cost" => SqlPositionFeedFields.PnrCost,
        "transport_cost" => SqlPositionFeedFields.TransportCost,
        "consumables_cost" => SqlPositionFeedFields.ConsumablesCost,
        "other_cost" => SqlPositionFeedFields.OtherCost,
        "reserve_cost" => SqlPositionFeedFields.ReserveCost,
        "pnr_amount" => SqlPositionFeedFields.PnrAmount,
        "transport_amount" => SqlPositionFeedFields.TransportAmount,
        "smr_amount" => SqlPositionFeedFields.SmrAmount,
        "smr_percent" => SqlPositionFeedFields.SmrPercent,
        _ => 0
    };

    internal static SqlPositionFeedFields GroupFor(SqlTotalsArticle article) =>
        GroupFor(SqlTotalsArticlePolicy.Column(article));

    public static SqlTotalsArticleFeed Capture(SqlConnection conn, SqlTransaction tx, long contractId,
        SqlPositionFeedFields fields = SqlPositionFeedFields.TotalsArticles, CancellationToken token = default,
        bool requireCompleteGuardCoverage = false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var view = SqlNoteFeedView.ForTotalsArticles(contractId, fields);
        if (!view.IsTotalsArticles) throw new ArgumentException("Expected internal totals articles.", nameof(fields));
        var cursor = SqlWriteNotificationFeed.CaptureCursor(conn, tx, token, requireCompleteGuardCoverage);
        var original = SqlTotalsArticleOriginal.Capture(conn, tx, contractId, token);
        if (original.ProtocolEpoch != cursor.ProtocolEpoch)
            throw new SqlWriteDependencyException("Totals article epoch changed.");
        return new(original, view, cursor);
    }

    public static Task<SqlTotalsArticleFeed> CaptureAsync(string connectionString, long contractId,
        SqlPositionFeedFields fields = SqlPositionFeedFields.TotalsArticles, CancellationToken token = default) =>
        SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) => Capture(conn, tx, contractId, fields, ct), token);

    internal static Task<SqlTotalsArticleFeed> CaptureOwnedSchema32Async(string cs, string nonce,
        long contractId, SqlPositionFeedFields fields = SqlPositionFeedFields.TotalsArticles, CancellationToken token = default)
    {
        var view = SqlNoteFeedView.ForTotalsArticles(contractId, fields);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, ct))
                throw new InvalidOperationException("Schema32 article fixture admission changed.");
            return CaptureOwnedSchema32(conn, tx, contractId, view.Fields, ct);
        }, token);
    }

    // Internal callers have already proved exact owned provenance and
    // required adapter admission in this active Snapshot.
    internal static SqlTotalsArticleFeed CaptureOwnedSchema32(SqlConnection conn, SqlTransaction tx,
        long contractId, SqlPositionFeedFields fields, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var view = SqlNoteFeedView.ForTotalsArticles(contractId, fields);
        var cursor = SqlWriteNotificationFeed.CaptureCursor(conn, tx, token, requireCompleteGuardCoverage: true);
        var original = SqlTotalsArticleOriginal.Read(conn, tx, contractId, token, schema32Fixture: true);
        if (original.ProtocolEpoch != cursor.ProtocolEpoch)
            throw new SqlWriteDependencyException("Schema32 article epoch changed.");
        return new(original, view, cursor);
    }

    // Known narrow scalar events cannot alter these independent internal cost
    // articles. Everything structural/unknown still forces resynchronization.
    internal static SqlNoteFeedPlan Plan(SqlNoteFeedReadTicket ticket, SqlWriteFeedPage page, CancellationToken token)
    {
        var changed = (SqlPositionFeedFields)0;
        var overlaps = false;
        foreach (var notification in page.Notifications)
        {
            token.ThrowIfCancellationRequested();
            if (!page.ContainsNotificationAfter(ticket.Cursor, notification))
                return new(SqlNoteFeedRefreshState.RequiresResync, [], "InvalidNotificationWindow");
            foreach (var target in notification.Targets)
            {
                if (SqlTrashForgetCommand.IsTrashOnlyTarget(target)) continue;
                if (target.Entity == SqlWriteEntity.Position && SqlPositionFeedProjection.GroupFor(target.Field) != 0 ||
                    target.Entity == SqlWriteEntity.Procurement && SqlProcurementFeedProjection.GroupFor(target.Field) != 0)
                    continue;
                if (target.Entity != SqlWriteEntity.Contract || GroupFor(target.Field) == 0)
                    return new(SqlNoteFeedRefreshState.RequiresResync, [], "UnsupportedNotificationScope");
                var group = GroupFor(target.Field);
                // Only known direct article targets are independent across contracts.
                if (target.Id != ticket.View.ContractId) continue;
                if ((group & SqlPositionFeedFields.ClientTotalsArticles) != 0 &&
                    (ticket.View.Fields & SqlPositionFeedFields.ClientTotalsArticles) == 0)
                    return new(SqlNoteFeedRefreshState.RequiresResync, [], "ClientArticleProjectionNotEnabled");
                var field = group & ticket.View.Fields;
                if (field == 0) continue;
                overlaps |= ticket.Pending.Contains((target.Id, field));
                changed |= field;
            }
        }
        if (overlaps) return new(SqlNoteFeedRefreshState.DeferredPendingInput, [], "PendingArticleInput");
        return new(SqlNoteFeedRefreshState.Ready, []) { ArticleFields = changed };
    }
}
