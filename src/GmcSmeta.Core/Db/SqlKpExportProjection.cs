using GmcSmeta.Core.Domain;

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
