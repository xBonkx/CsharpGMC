using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    internal static bool SupportsExcelClipboardTable(Original section, IReadOnlyList<CopiedRow> rows, long? after)
    {
        if (rows.Count == 0 || rows.Count > SqlPositionOrderOriginal.MaxPositions - Members(section).Count ||
            rows.Any(row => row.Children is { Count: > 0 }) || SqlServerDatabase.ValidateCopiedRows(rows) is not null)
            return false;
        if (after is long anchor) return SupportsClipboardRoot(section, rows[0], anchor);
        if (!Admitted(section.Identity) || !section.RequiresProtectedIdentity || section.SystemId <= 0) return false;

        // A heading means the end of this exact section, not ID 0, the
        // previous section's row, or the end of the document. An empty
        // native tree naturally begins at order zero. Keep legacy order
        // without moving existing rows or silently compacting gaps.
        var native = Members(section).OrderBy(entry => entry.Order).ToArray();
        return !native.Where((entry, index) => entry.Order != index || entry.StageSource is not null).Any() &&
            SqlSectionOrderOriginal.MatchesDisplayedTree(native, native.Select(entry => (entry.Id, entry.ParentId)),
                SqlPositionOrderOriginal.MaxPositions, minEntries: 0);
    }

    internal static SqlRootPositionInsertCommand CreateOwnedExcelClipboardTable(string nonce, Original section,
        IReadOnlyList<CopiedRow> rows, IReadOnlyList<long> catalog, long? after, Guid operation, Guid owner)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || rows.Count != catalog.Count || catalog.Any(id => id <= 0) ||
            !SupportsExcelClipboardTable(section, rows, after))
            throw new SqlWriteDependencyException("Изменились состав строк, раздел или справочник. Вставка отменена.");
        return new(nonce, section with { Members = Array.AsReadOnly(Members(section).ToArray()) }, operation, owner,
            afterId: after, batch: rows.Select((row, i) => new ClipboardRoot(row with { Children = null }, catalog[i])).ToArray());
    }
}
