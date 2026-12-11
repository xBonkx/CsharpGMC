using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    /// <summary>Reuse only immutable presentation collections of an exactly
    /// equal, revision-fenced SQL readback. The returned record is derived
    /// from observed, preserving its actual origin and document totals.</summary>
    public static CostSummaryData? TryReuseEqualReadback(CostSummaryData preview, CostSummaryData observed,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        // Compare every scalar/record field, including SQL origin, document
        // totals and SMR, independently from collection identity.
        var equivalent = observed with
        {
            Systems = preview.Systems, Rows = preview.Rows, Extra = preview.Extra,
            Notes = preview.Notes, SystemParents = preview.SystemParents,
        };
        if (equivalent != preview ||
            !CostReadbackEquality.Ordered(preview.Systems, observed.Systems, token) ||
            !CostReadbackEquality.Ordered(preview.Rows, observed.Rows, token) ||
            !CostReadbackEquality.Ordered(preview.Extra, observed.Extra, token) ||
            !CostReadbackEquality.Ordered(preview.Notes, observed.Notes, token) ||
            !CostReadbackEquality.Mapping(preview.SystemParents, observed.SystemParents, token))
            return null;
        return equivalent;
    }

    public static CostSummaryData PreviewSmrMarkup(CostSummaryData data, IReadOnlySet<long> ids, decimal percent)
    {
        return MapSummaryPreview(data, row =>
        {
            if (!ids.Contains(row.Id) || row.UWcost is null or 0m) return row;
            var price = SqlServerCostOperations.PriceFromMarkup(row.UWcost.Value, percent);
            if (price < 0m || price > NumberText.MaxNumber)
                throw new ArgumentOutOfRangeException(nameof(percent), "Цена СМР вне допустимого диапазона.");
            return FinalizeRow(row with { MCost = row.ComponentCost, UWsell = price });
        });
    }

    /// <summary>Pending presentation only. SQL remains authoritative; use the same
    /// financial finalizer, actual invoice priority and component base as the reader.</summary>
    public static CostSummaryData PreviewCell(CostSummaryData data, IReadOnlyList<long> ids, string column, string text)
    {
        var trimmed = text.Trim();
        decimal? number = trimmed.Length == 0 ? null : NumberText.Parse(trimmed);
        if (column is "m_mcost" or "m_msell" or "t_cost" or "t_sell")
        {
            var index = -1;
            for (var i = 0; i < data.Extra.Count; i++)
                if (data.Extra[i].Kind == "trans") { index = i; break; }
            var old = index >= 0 ? data.Extra[index] : (Name: "Транспорт", Cost: 0m, Sell: 0m, Kind: "trans");
            var next = column is "m_mcost" or "t_cost"
                ? (old.Name, number ?? 0m, old.Sell, old.Kind)
                : (old.Name, old.Cost, number ?? 0m, old.Kind);
            // An absent transport article still follows the original add
            // semantics, including zero; only an existing exact no-op is reused.
            if (index >= 0 && next == old) return data;
            var extra = data.Extra.ToList();
            if (index >= 0) extra[index] = next; else extra.Add(next);
            return data with { Extra = extra };
        }
        var chosen = ids.ToHashSet();
        return MapSummaryPreview(data, previous =>
        {
            if (!chosen.Contains(previous.Id)) return previous;
            var raw = previous with { MCost = previous.ComponentCost };
            raw = column switch
            {
                "name" => raw with { Name = trimmed, Work = EstimateStatistics.IsWorkName(trimmed) },
                "unit" => raw with { Unit = trimmed },
                "supplier" => raw with { Supplier = trimmed },
                "qty" => raw with { Qty = number ?? throw new InvalidOperationException("Количество не может быть пустым.") },
                "m_ucost" => raw with { Plan = number, UCost = EffectiveUnitCost(raw.FactPrice, number) },
                "m_uprice" => raw with { UPrice = number ?? 0m },
                "w_ucost" => raw with { UWcost = number },
                "w_usell" => raw with { UWsell = number },
                _ => throw new InvalidOperationException("Неизвестное поле сводной.")
            };
            return FinalizeRow(raw);
        });
    }

    // Only changed records are replaced. An unchanged projection keeps its
    // exact identity, so the UI can avoid rebuilding it while SQL still saves.
    private static CostSummaryData MapSummaryPreview(CostSummaryData data,
        Func<CostSummaryRow, CostSummaryRow> transform)
    {
        CostSummaryRow[]? next = null;
        for (var i = 0; i < data.Rows.Count; i++)
        {
            var old = data.Rows[i];
            var updated = transform(old);
            if (updated != old)
            {
                next ??= data.Rows.ToArray();
                next[i] = updated;
            }
        }
        return next is null ? data : data with { Rows = next };
    }
}
