using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    public static CostSummaryData PreviewSmrMarkup(CostSummaryData data, IReadOnlySet<long> ids, decimal percent)
    {
        var rows = data.Rows.Select(row =>
        {
            if (!ids.Contains(row.Id) || row.UWcost is null or 0m) return row;
            var price = SqlServerCostOperations.PriceFromMarkup(row.UWcost.Value, percent);
            if (price < 0m || price > NumberText.MaxNumber)
                throw new ArgumentOutOfRangeException(nameof(percent), "Цена СМР вне допустимого диапазона.");
            return FinalizeRows(new[] { row with { MCost = row.ComponentCost, UWsell = price } }).Single();
        }).ToArray();
        return data with { Rows = rows };
    }

    /// <summary>Pending presentation only. SQL remains authoritative; use the same
    /// financial finalizer, actual invoice priority and component base as the reader.</summary>
    public static CostSummaryData PreviewCell(CostSummaryData data, IReadOnlyList<long> ids, string column, string text)
    {
        var trimmed = text.Trim();
        decimal? number = trimmed.Length == 0 ? null : NumberText.Parse(trimmed);
        if (column is "m_mcost" or "m_msell" or "t_cost" or "t_sell")
        {
            var extra = data.Extra.ToList();
            var index = extra.FindIndex(e => e.Kind is "trans" or "transport");
            var old = index >= 0 ? extra[index] : (Name: "Транспорт", Cost: 0m, Sell: 0m, Kind: "trans");
            var next = column is "m_mcost" or "t_cost"
                ? (old.Name, number ?? 0m, old.Sell, old.Kind)
                : (old.Name, old.Cost, number ?? 0m, old.Kind);
            if (index >= 0) extra[index] = next; else extra.Add(next);
            return data with { Extra = extra, ContractPayable = null };
        }
        var chosen = ids.ToHashSet();
        var rows = data.Rows.Select(previous =>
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
            return FinalizeRows(new[] { raw }).Single();
        }).ToArray();
        var result = data with { Rows = rows };
        if (data.MaterialContract.HasValue && column is ("qty" or "m_uprice"))
        {
            var material = Money.Round2(rows.Sum(row => data.RoundMaterialRows
                ? Money.Amount(row.Qty, row.UPrice) : row.Qty * row.UPrice));
            result = result with { MaterialContract = material, ContractPayable = null,
                SmrContract = data.SmrMode == "percent" ? Money.Round2(material * data.SmrPercent / 100m) : data.SmrContract };
        }
        return result;
    }
}
