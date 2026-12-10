using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>One financial breakdown for both cost tabs. Names never move money
/// between columns; non-position articles have their own subtotal.</summary>
public sealed record CostSummaryAmounts(decimal MaterialCost, decimal MaterialSell,
    decimal WorkCost, decimal WorkSell, decimal OtherCost, decimal OtherSell,
    decimal DocumentMaterialSell, decimal DocumentWorkSell)
{
    public decimal TotalCost => MaterialCost + WorkCost + OtherCost;
    public decimal PositionSell => MaterialSell + WorkSell + OtherSell;
    public decimal DocumentSell => DocumentMaterialSell + DocumentWorkSell + OtherSell;
    public decimal MaterialMargin => DocumentMaterialSell - MaterialCost;
    public decimal WorkMargin => DocumentWorkSell - WorkCost;
    public decimal Margin => DocumentSell - TotalCost;

    public static CostSummaryAmounts Calculate(CostSummaryData data)
    {
        decimal materialCost = 0m, materialSell = 0m, workCost = 0m, workSell = 0m;
        foreach (var row in data.Rows)
        {
            materialCost += row.MCost;
            materialSell += row.MSell;
            workCost += row.WCost;
            workSell += row.WSell;
        }
        decimal otherCost = 0m, otherSell = 0m;
        foreach (var extra in data.Extra)
        {
            if (extra.Kind == "mat") { materialCost += extra.Cost; materialSell += extra.Sell; }
            else if (extra.Kind == "works") { workCost += extra.Cost; workSell += extra.Sell; }
            else { otherCost += extra.Cost; otherSell += extra.Sell; }
        }
        return new(materialCost, materialSell, workCost, workSell, otherCost, otherSell,
            data.DocumentTotals?.Materials ?? materialSell,
            data.DocumentTotals?.Smr ?? data.SmrContract);
    }
}
