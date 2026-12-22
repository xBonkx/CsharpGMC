using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlSystemCopyCommand
{
    // The catalog is shared. Excel row numbers are provenance, never position IDs.
    // ReadNative proves completeness and pins the same bytes for admission and history.
    private static void RequirePlainCrossSource(SqlConnection conn, SqlTransaction tx, DisplayedShape shown,
        CancellationToken ct, bool acrossObjects)
    {
        using var cmd = new SqlCommand(PositionShapeSql + """

            SELECT p.id,p.formulas,p.extra_json,p.name,p.unit,p.catalog_item_id,c.[key],p.source_row,p.qty,p.price,p.purchase_price
            FROM @expectedPositions e JOIN dbo.positions p WITH (FORCESEEK)
                ON p.id=e.id AND p.system_id=e.system_id
            LEFT JOIN dbo.catalog_items c WITH (FORCESEEK) ON c.id=p.catalog_item_id
            ORDER BY p.id;
            """, conn, tx);
        BindPositionShape(cmd, shown.Positions);
        using var cancel = SqlReadCancellation.Register(cmd, ct);
        using var rows = SqlReadCancellation.ExecuteReader(cmd, ct);
        var budget = new SqlFeedProjectionBudget();
        string? Read(int i)
        {
            budget.Charge(rows, i);
            return rows.IsDBNull(i) ? null : rows.GetString(i);
        }
        var parents = shown.Positions.Select(p => p.ParentId).ToHashSet();
        foreach (var position in shown.Positions)
        {
            ct.ThrowIfCancellationRequested();
            if (!rows.Read() || SqlInteger.ReadInt64(rows, 0) != position.Id) throw Changed();
            double? Number(int i) => rows.IsDBNull(i) ? null : rows.GetDouble(i);
            if (!CopyFormulaValuesMatch(Read(1), position.ParentId is null && !parents.Contains(position.Id),
                Number(8), Number(9), Number(10))) throw Changed();
            if (!acrossObjects) continue;
            RequirePortableExtra(Read(2));
            if (!rows.IsDBNull(5) && (SqlInteger.ReadInt64(rows, 5) <= 0 ||
                Catalog.Key(Read(3), Read(4)) != Read(6))) throw Changed();
            if (!rows.IsDBNull(7) && SqlInteger.ReadInt64(rows, 7) is <= 0 or > 1048576) throw Changed();
        }
        if (rows.Read() || rows.NextResult()) throw Changed();
    }

    internal static void RequirePortableExtra(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Changed();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in doc.RootElement.EnumerateObject())
                if (!names.Add(field.Name) || field.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    throw Changed();
            if ((names.Contains("m2_sys") || names.Contains("m2_order")) &&
                AreaCollapsePlan.OriginalLocation(text) is null) throw Changed();
        }
        catch (JsonException) { throw Changed(); }
    }
}
