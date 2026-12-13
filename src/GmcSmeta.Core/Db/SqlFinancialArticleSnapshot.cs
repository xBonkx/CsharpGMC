using System.Collections.ObjectModel;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Candidate coherent full financial bootstrap for the same narrow
/// schema28 KP as the article writer. Only article-only windows (plus proven
/// nonfinancial notes) can patch this snapshot. No WPF admission or writer.</summary>
public sealed class SqlFinancialArticleSnapshot
{
    public SqlTotalsArticleOriginal Original { get; }
    public SqlNoteFeedView View { get; }
    public SqlWriteFeedCursor Cursor { get; }
    public CostSummaryData Summary => Amounts.Data;
    public CostTotalsData Totals { get; }
    public CostSummaryAmounts.Snapshot Amounts { get; }

    private SqlFinancialArticleSnapshot(SqlTotalsArticleOriginal original, SqlNoteFeedView view,
        SqlWriteFeedCursor cursor, CostSummaryAmounts.Snapshot amounts, CostTotalsData totals)
    { Original = original; View = view; Cursor = cursor; Amounts = amounts; Totals = totals; }

    public static Task<SqlFinancialArticleSnapshot> CaptureAsync(string connectionString, int contractId,
        CancellationToken token = default)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        return SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) => Capture(conn, tx, contractId, ct), token);
    }

    internal static SqlFinancialArticleSnapshot Capture(SqlConnection conn, SqlTransaction tx, int contractId,
        CancellationToken token)
    {
        var articles = SqlTotalsArticleFeed.Capture(conn, tx, contractId, token: token);
        if (!SqlWriteProtocolAdmission.HasCompleteGuardCoverage(conn, tx, token))
            throw new SqlWriteDependencyException("Complete financial guard coverage required.");
        // The narrow article original has already validated schema28 in this
        // transaction. The exact existing financial readers own all formulas.
        var summary = SqlServerCostSummary.Summary(conn, contractId, out var documentTotals, out var rules,
            token, transaction: tx, rehearsalSchema: 28);
        if (documentTotals is null || documentTotals.Id != contractId)
            throw new SqlWriteDependencyException("Financial document totals missing.");
        var totals = SqlServerCostTotals.BuildTotals(conn, contractId, summary, documentTotals, rules, token, tx);
        // The freshly built lists are local to this bootstrap. Wrap instead of
        // copying all rows again, and do not expose mutable predecessors.
        summary = summary with
        {
            Rows = Freeze(summary.Rows), Systems = Freeze(summary.Systems),
            Extra = Freeze(summary.Extra), Notes = Freeze(summary.Notes),
            SystemParents = new ReadOnlyDictionary<long, long>(summary.SystemParents.ToDictionary(p => p.Key, p => p.Value))
        };
        totals = totals with { Lines = Freeze(totals.Lines) };
        if (!TryProject(summary, totals, articles.Original, out var verified, out var verifiedTotals) ||
            !summary.Extra.SequenceEqual(verified.Extra) || !summary.Notes.SequenceEqual(verified.Notes) ||
            !totals.Lines.SequenceEqual(verifiedTotals.Lines))
            throw new SqlWriteDependencyException("Article financial baseline differs from canonical full projection.");
        token.ThrowIfCancellationRequested();
        return new(articles.Original, articles.View, articles.Cursor, CostSummaryAmounts.PrepareSnapshot(summary, token), totals);
    }

    private static IReadOnlyList<T> Freeze<T>(IReadOnlyList<T> source) =>
        source is List<T> list ? list.AsReadOnly() : Array.AsReadOnly(source.ToArray());

    /// <summary>Read on the existing worker. Owner must use the SAME gate/ticket,
    /// retire on any local editor or source change, publish Next atomically and
    /// only then ConfirmPublished(Readback). Null Next is never publishable.</summary>
    public Task<SqlFinancialArticleRefresh> ReadNextAsync(string connectionString, SqlNoteFeedReadTicket ticket,
        CancellationToken token = default, int pageSize = 64)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) => ReadNext(conn, tx, ticket, ct, pageSize), token);
    }

    internal SqlFinancialArticleRefresh ReadNext(SqlConnection conn, SqlTransaction tx, SqlNoteFeedReadTicket ticket,
        CancellationToken token, int pageSize = 64)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (!ReferenceEquals(ticket.View, View) || !ReferenceEquals(ticket.Cursor, Cursor) ||
            !CostSummaryOrigin.Matches(Summary, conn, checked((int)View.ContractId)))
            throw new InvalidOperationException("Financial ticket is not from the exact published source.");
        var readback = SqlNoteFeedReadback.Read(conn, tx, ticket, pageSize, token);
        if (readback.State != SqlNoteFeedRefreshState.Ready)
            return new(readback, null);
        SqlFinancialArticleRefresh Resync(string reason) =>
            new(new(ticket, readback.Page, SqlNoteFeedRefreshState.RequiresResync, [], reason), null);

        // A narrow article feed may legitimately ignore row edits. A complete
        // financial projection must NOT do so. Refuse partial windows: reading
        // current article values could otherwise jump ahead of unseen events.
        if (!IsCompleteArticleWindow(Cursor, readback.Page))
            return Resync("FinancialDependenciesChanged");
        if (!SqlWriteProtocolAdmission.HasCompleteGuardCoverage(conn, tx, token))
            return Resync("FinancialGuardCoverageChanged");
        if (readback.ArticleFields == 0)
            return new(readback, new(Original, View, readback.Page.Cursor, Amounts, Totals));

        var observed = readback.ArticleOriginal;
        if (observed is null || !Original.SameIdentity(observed))
            return Resync("FinancialArticleIdentityChanged");
        foreach (var article in SqlTotalsArticlePolicy.Articles)
        {
            token.ThrowIfCancellationRequested();
            if ((readback.ArticleFields & SqlTotalsArticleFeed.GroupFor(article)) == 0 &&
                !Original.Value(article).Equals(observed.Value(article)))
                return Resync("UnexpectedArticleChange");
        }
        var original = Original.MergeObserved(readback);
        if (!TryProject(Summary, Totals, original, out var summary, out var totals))
            return Resync("FinancialArticleProjectionChanged");
        var amounts = CostSummaryAmounts.TryUpdateSnapshot(Amounts, summary, token) ??
            CostSummaryAmounts.PrepareSnapshot(summary, token);
        token.ThrowIfCancellationRequested();
        return new(readback, new(original, View, readback.Page.Cursor, amounts, totals));
    }

    internal static bool IsCompleteArticleWindow(SqlWriteFeedCursor cursor, SqlWriteFeedPage page)
    {
        if (cursor.IsPartial || page.RequiresResync || page.MoreInWindow || page.Cursor.IsPartial ||
            page.Cursor.ProtocolEpoch != cursor.ProtocolEpoch ||
            page.Cursor.TrackingStartVersion != cursor.TrackingStartVersion ||
            page.Cursor.JournalTableObjectId != cursor.JournalTableObjectId || page.Cursor.Version < cursor.Version)
            return false;
        foreach (var notification in page.Notifications)
        {
            if (notification.ProtocolEpoch != cursor.ProtocolEpoch || notification.CommitVersion <= cursor.Version ||
                notification.CommitVersion > page.Cursor.Version) return false;
            foreach (var target in notification.Targets)
            {
                if (target.Entity == SqlWriteEntity.Contract && SqlTotalsArticleFeed.GroupFor(target.Field) != 0) continue;
                // Neither note column participates in Summary/Totals. All
                // other position/procurement fields and unknown scopes fail closed.
                if (target.Entity is SqlWriteEntity.Position or SqlWriteEntity.Procurement && target.Field == "note") continue;
                return false;
            }
        }
        return true;
    }

    private static bool TryProject(CostSummaryData before, CostTotalsData totals,
        SqlTotalsArticleOriginal original, out CostSummaryData next, out CostTotalsData nextTotals)
    {
        next = before; nextTotals = totals;
        if (totals.Lines.Count != 7 ||
            !totals.Lines.Select(l => l.Key).SequenceEqual(new[] { "mat", "smr", "pnr", "trans", "consumables", "other", "reserve" }))
            return false;
        decimal? Cost(SqlTotalsArticle article) => original.Value(article).Value is double value ? Money.FromDouble(value) : null;
        var pnr = Cost(SqlTotalsArticle.PnrCost);
        var trans = Cost(SqlTotalsArticle.TransportCost);
        var consumables = Cost(SqlTotalsArticle.ConsumablesCost);
        var other = Cost(SqlTotalsArticle.OtherCost);
        var reserve = Cost(SqlTotalsArticle.ReserveCost);
        // Preserve the separately computed expenses and outside-KP material
        // subtotal, and the exact customer-side inputs from the full snapshot.
        var extra = before.Extra.Where(e => e.Kind is "works" or "mat").ToList();
        var notes = new List<string>();
        CostArticleProjection.Append(extra, notes, pnr, totals.Lines[2].Sell ?? 0m,
            trans, totals.Lines[3].Sell ?? 0m, consumables, other, reserve);
        if (!before.Extra.SequenceEqual(extra) || !before.Notes.SequenceEqual(notes))
            next = before with { Extra = extra.AsReadOnly(), Notes = notes.AsReadOnly() };
        var costs = new[] { pnr, trans, consumables, other, reserve };
        var lines = totals.Lines.ToArray();
        var changed = false;
        for (var i = 0; i < costs.Length; i++)
        {
            var cost = CostArticleProjection.DisplayCost(costs[i]);
            if (lines[i + 2].Cost == cost) continue;
            lines[i + 2] = lines[i + 2] with { Cost = cost };
            changed = true;
        }
        if (changed) nextTotals = totals with { Lines = Array.AsReadOnly(lines) };
        return true;
    }
}

public sealed class SqlFinancialArticleRefresh
{
    public SqlNoteFeedRefreshResult Readback { get; }
    public SqlFinancialArticleSnapshot? Next { get; }
    internal SqlFinancialArticleRefresh(SqlNoteFeedRefreshResult readback, SqlFinancialArticleSnapshot? next)
    { Readback = readback; Next = next; }
}
