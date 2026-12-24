using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Final evidence for the staged export, not a writer or a new estimate reader.</summary>
internal static class SqlKpExportProjection
{
    private static bool HasCompleteHistory(SqlWriteFeedCursor cursor, SqlWriteFeedPage page, long minimum) =>
        !page.RequiresResync && !page.MoreInWindow && page.Cursor.IsCompletedContinuationOf(cursor) &&
        !SqlFeedSnapshot.CannotRetainHistory(page.Cursor, cursor, minimum) &&
        page.Notifications.All(notification => page.ContainsNotificationAfter(cursor, notification));

    // Call only after current schema admission in the same Snapshot.
    // Unknown/cross-scope journal targets are not proof that A changed or stayed the same.
    // Read A's existing complete inputs again only when the cheap feed proof cannot suffice.
    internal static SqlWriteFeedCursor Confirm(SqlWriteFeedCursor cursor, IReadOnlySet<string> expectedKinds,
        SqlWriteFeedPage page, long minimum, IReadOnlySet<string> enabledKinds, Func<bool> matches) =>
        HasCompleteHistory(cursor, page, minimum) && expectedKinds.SetEquals(enabledKinds) &&
        (SqlWriteNotificationFeed.CanReuseUnchangedProjection(cursor, page, SqlTrashForgetCommand.IsTrashOnlyTarget) || matches())
            ? page.Cursor : throw new SqlWriteDependencyException("Данные сметы изменились. Обновите документ и повторите экспорт.");

    // Keep SQL Snapshot work confined to readback. Compute an exact comparison
    // of the returned inputs after the read transaction is disposed.
    internal static async Task<SqlWriteFeedCursor> VerifyAsync<T>(string connection, string nonce,
        SqlWriteFeedCursor? cursor, IReadOnlySet<string>? kinds,
        Func<SqlConnection, SqlTransaction, CancellationToken, T> read,
        Func<T, bool> matches, CancellationToken token,bool alwaysRead=false) where T : class
    {
        if (cursor is not { IsPartial: false } || kinds is null)
            throw new SqlWriteDependencyException("Нет полного снимка экспорта.");
        var proof = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var page = SqlWriteNotificationFeed.ReadCompleteWindow(conn, tx, cursor, out var minimum, token: ct);
            if (!SqlFeedSnapshot.IsSchema32ReadAdmitted(conn, tx, ct))
                throw new SqlWriteDependencyException("Снимок экспорта больше недоступен. Повторите экспорт.");
            var enabled = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct);
            T? fresh = null;
            var validated = Confirm(cursor, kinds, page, minimum, enabled, () =>
            {
                fresh = read(conn, tx, ct) ?? throw new SqlWriteDependencyException("Не получены данные экспорта.");
                return true; // exact equality is still required below before returning this cursor
            });
            // Some newly combined source capabilities (not just unchanged
            // values) still need a native range proof on the same Snapshot.
            if (alwaysRead && fresh is null) fresh=read(conn,tx,ct)
                ?? throw new SqlWriteDependencyException("Не получены данные экспорта.");
            return (Cursor: validated, Fresh: fresh);
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (proof.Fresh is { } changed && !matches(changed))
            throw new SqlWriteDependencyException("Данные отчёта изменились. Обновите его и повторите экспорт.");
        token.ThrowIfCancellationRequested();
        return proof.Cursor;
    }

    internal static bool SameComparison(CompareResult expected, CompareResult fresh) =>
        expected.Rows.Count == fresh.Rows.Count &&
        expected.Rows.Zip(fresh.Rows).All(pair =>
            pair.First.Changed.SequenceEqual(pair.Second.Changed, StringComparer.Ordinal) &&
            pair.First == pair.Second with { Changed = pair.First.Changed }) &&
        expected == fresh with { Rows = expected.Rows };

    internal static bool SameSummary(CostSummaryData expected, CostSummaryData fresh) =>
        expected.Systems.SequenceEqual(fresh.Systems) && expected.Rows.SequenceEqual(fresh.Rows) &&
        expected.Extra.SequenceEqual(fresh.Extra) && expected.Notes.SequenceEqual(fresh.Notes, StringComparer.Ordinal) &&
        expected.SystemParents.Count == fresh.SystemParents.Count &&
        expected.SystemParents.All(pair => fresh.SystemParents.TryGetValue(pair.Key, out var parent) && parent == pair.Value) &&
        expected == fresh with
        {
            Systems = expected.Systems, Rows = expected.Rows, Extra = expected.Extra, Notes = expected.Notes,
            SystemParents = expected.SystemParents
        };

    internal static bool SameEstimate(EstimateDocument expected, EstimateDocument fresh) =>
        expected.Rows.SequenceEqual(fresh.Rows) && expected.PositionsInOrder.SequenceEqual(fresh.PositionsInOrder) &&
        SameMap(expected.NativeSectionOrders, fresh.NativeSectionOrders) &&
        SameMap(expected.NativeSectionSources, fresh.NativeSectionSources) &&
        SameMap(expected.NativePositionOrders, fresh.NativePositionOrders) &&
        expected == fresh with
        {
            Rows = expected.Rows, PositionsInOrder = expected.PositionsInOrder,
            NativeSectionOrders = expected.NativeSectionOrders, NativeSectionSources = expected.NativeSectionSources,
            NativePositionOrders = expected.NativePositionOrders
        };

    internal static bool SameAmounts(IReadOnlyDictionary<int, decimal> expected, IReadOnlyDictionary<int, decimal> fresh) =>
        SameMap(expected, fresh);

    internal static bool SameRequisites(SqlServerKpRequisites.Values expected, SqlServerKpRequisites.Values fresh) =>
        expected.CompanyHeader.SequenceEqual(fresh.CompanyHeader, StringComparer.Ordinal) &&
        (expected.CompanyLogo is null ? fresh.CompanyLogo is null :
            fresh.CompanyLogo is not null && expected.CompanyLogo.AsSpan().SequenceEqual(fresh.CompanyLogo)) &&
        expected == fresh with { CompanyHeader = expected.CompanyHeader, CompanyLogo = expected.CompanyLogo };

    private static bool SameMap<T>(IReadOnlyDictionary<int, T>? expected, IReadOnlyDictionary<int, T>? fresh) =>
        expected is null ? fresh is null : fresh is not null && expected.Count == fresh.Count &&
        expected.All(pair => fresh.TryGetValue(pair.Key, out var value) && EqualityComparer<T>.Default.Equals(pair.Value, value));
}
