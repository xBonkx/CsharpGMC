namespace GmcSmeta.Core.Domain;

/// <summary>Shared summary edit policy: signed estimates permit internal procurement costs,
/// never customer price, quantities, names or work selling prices.</summary>
public static class SummaryCommandPolicy
{
    public static bool CanWriteField(string field, bool locked) => field switch
    {
        "purchase_price" or "work_cost" or "transport_cost" or "supplier" => true,
        "name" or "unit" or "qty" or "price" or "work_sell" or "transport_amount" or "markup" => !locked,
        _ => false
    };

    // A physical row within the supplier view targets one position, never all rows from its supplier.
    internal static string? SingleRowWorkSupplier(string mode, string kind, string column,
        long position, IReadOnlyList<long> members, string supplier) =>
        mode == "sup" && kind == "pos" && column is ("w_ucost" or "w_usell") &&
        position > 0 && members.Count == 1 && members[0] == position && supplier.Length > 0
            ? supplier : null;

    public static long[] SupplierSelection(IReadOnlyList<long> positionIds)
    {
        if (positionIds.Any(id => id <= 0))
            throw new ArgumentException("Некорректный ID позиции.", nameof(positionIds));
        return positionIds.Distinct().ToArray();
    }

    public static long[] SupplierTargetIds(IEnumerable<(string Kind, IReadOnlyList<long> Ids)> rows)
    {
        var ids = new HashSet<long>();
        foreach (var row in rows)
        {
            if (row.Kind is not ("pos" or "system") || row.Ids.Count == 0 || row.Ids.Any(id => id <= 0))
                return Array.Empty<long>();
            foreach (var id in row.Ids) ids.Add(id);
        }
        return ids.OrderBy(id => id).ToArray();
    }

    // Position-only commands (e.g. markup) cannot overlap two physical
    // cohorts. Supplier header+leaf union is intentionally a different policy.
    internal static long[] ExactPositionSelection(IEnumerable<(string Kind, long PositionId, IReadOnlyList<long> Ids)> rows)
    {
        var ids = new List<long>();
        var seen = new HashSet<long>();
        foreach (var row in rows)
        {
            if (row.Kind != "pos" || row.Ids.Count == 0 ||
                (row.Ids.Count == 1 ? row.PositionId != row.Ids[0] : row.PositionId != 0)) return [];
            foreach (var id in row.Ids)
            {
                if (id <= 0 || !seen.Add(id)) return [];
                ids.Add(id);
            }
        }
        return ids.ToArray();
    }

    public static bool CanEdit(string kind, string column, bool transport, bool work,
        int memberCount, long positionId, bool locked)
    {
        if (kind == "extra")
            return transport && (column switch
            {
                "m_mcost" or "t_cost" => CanWriteField("transport_cost", locked),
                "m_msell" or "t_sell" => CanWriteField("transport_amount", locked),
                _ => false
            });
        if (kind is not ("pos" or "system") || (memberCount <= 0 && positionId <= 0)) return false;
        if (kind == "system" && column is not ("supplier" or "m_ucost" or "m_uprice" or "w_ucost" or "w_usell" or "markup"))
            return false;
        if (column == "qty" && (kind != "pos" || memberCount > 1)) return false;
        var field = column switch
        {
            "name" => "name", "unit" => "unit", "qty" => "qty", "supplier" => "supplier",
            "m_ucost" => "purchase_price", "m_uprice" => "price",
            "w_ucost" => "work_cost", "w_usell" => "work_sell",
            "markup" => "markup",
            _ => ""
        };
        return CanWriteField(field, locked);
    }
}
