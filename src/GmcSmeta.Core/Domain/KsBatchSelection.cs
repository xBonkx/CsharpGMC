using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

public readonly record struct KsBatchSelectionRow(bool IsSection, long SystemId, long PositionId);

/// <summary>Resolve selected section/position rows against the authoritative act sheet.
/// The editor retains all signature, revision, confirmation and persistence guards.</summary>
public static class KsBatchSelection
{
    // The owner prepares this index only for its completed native act sheet.
    // Key by the exact published sheet instance, never by document/act ID or
    // displayed totals. Readback and with-expressions create a different sheet.
    // The index contains the immutable native rows, not projected copies.
    private sealed class SheetRows(IReadOnlyDictionary<long, SqlServerActs.ActSheetRow> positions)
    {
        internal IReadOnlyDictionary<long, SqlServerActs.ActSheetRow> Positions => positions;
    }

    private static readonly ConditionalWeakTable<SqlServerActs.ActSheetData, SheetRows> PreparedSheets = new();

    internal static bool PrepareSheet(SqlServerActs.ActSheetData sheet, CancellationToken token)
    {
        if (PreparedSheets.TryGetValue(sheet, out _)) return true;
        var positions = new Dictionary<long, SqlServerActs.ActSheetRow>(sheet.Positions.Count);
        foreach (var row in sheet.Positions)
        {
            token.ThrowIfCancellationRequested();
            // Do not publish a questionable shortcut. The original resolver
            // retains its exact duplicate-ID rejection on the fallback.
            if (!positions.TryAdd(row.PositionId, row)) return false;
        }
        token.ThrowIfCancellationRequested();
        PreparedSheets.GetValue(sheet, _ => new(positions));
        return true;
    }

    internal static IReadOnlyDictionary<long,SqlServerActs.ActSheetRow>? PreparedRowsFor(SqlServerActs.ActSheetData sheet) =>
        PreparedSheets.TryGetValue(sheet,out var prepared) ? prepared.Positions : null;

    private static KsBatchPosition FromSheet(SqlServerActs.ActSheetRow row) =>
        new(row.PositionId, row.QtyByKp, row.ClosedByOthers, row.LineQty,
            row.Price, row.OutOfKp, (row.LineFormula ?? "").Contains('@'));

    internal static List<KsBatchPosition> ResolveSheet(SqlServerActs.ActSheetData sheet,
        IEnumerable<KsBatchSelectionRow> rows, IEnumerable<KsBatchSelectionRow> selection) =>
        PreparedSheets.TryGetValue(sheet, out var prepared)
            ? ResolveCore(prepared.Positions, FromSheet, rows, selection)
            : Resolve(sheet.Positions.Select(FromSheet), rows, selection);

    public static List<KsBatchPosition> Resolve(IEnumerable<KsBatchPosition> positions,
        IEnumerable<KsBatchSelectionRow> rows, IEnumerable<KsBatchSelectionRow> selection) =>
        ResolveCore(positions.ToDictionary(p => p.PositionId), static p => p, rows, selection);

    private static List<KsBatchPosition> ResolveCore<T>(IReadOnlyDictionary<long,T> byId,
        Func<T,KsBatchPosition> project, IEnumerable<KsBatchSelectionRow> rows,
        IEnumerable<KsBatchSelectionRow> selection)
    {
        // A selected position needs no traversal of all displayed rows at all.
        // Section expansion must still follow their actual order and membership,
        // including hidden children, rather than assuming raw sheet membership.
        ILookup<long,long>? bySystem = null;
        var chosen = new HashSet<long>();
        var result = new List<KsBatchPosition>();
        void Add(long id)
        {
            if (chosen.Add(id) && byId.TryGetValue(id, out var state)) result.Add(project(state));
        }
        foreach (var row in selection)
        {
            if (row.IsSection)
            {
                bySystem ??= rows.Where(r => !r.IsSection).ToLookup(r => r.SystemId, r => r.PositionId);
                foreach (var id in bySystem[row.SystemId]) Add(id);
            }
            else Add(row.PositionId);
        }
        return result;
    }
}
