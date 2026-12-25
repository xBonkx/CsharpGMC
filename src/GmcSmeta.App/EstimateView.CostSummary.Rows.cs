using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // ------------------------------------------------------------------ row factory
    private static string SumText(decimal v) => Math.Abs(v) >= 0.005m ? Money.Format(v) : "";

    private static string SummaryGroupCountText(int count) => $"{count} поз.";

    private static string SummaryGroupRateText(decimal? value) => value is { } v && v != 0m ? Money.Format(v) : "";

    internal static string SummaryMarkupText(decimal? cost, decimal? sell) =>
        cost is { } wc && wc != 0m && sell is { } ws ? ((ws - wc) / wc * 100m).ToString("0.00", Ru).Replace('.', ',') : "";

    private static SummaryRow SummaryRowFromRec(SummaryRec r, HashSet<string> kinds, bool odd, bool indented = false)
    {
        var costTip = r.Fact
            ? "Закуп — факт по счёту (из закупок). Вписанное здесь станет плановым закупом"
            : r.Kids ? "Закуп строки + её комплектующие (в «Материалы: закуп»)" : "";
        var cost = SummaryMoneyDisplay.Unit(r.UCost, r.UCostDiff, isPrice: false, forceMissing: r.NoCost);
        var price = SummaryMoneyDisplay.Unit(r.UPrice, r.UPriceDiff, isPrice: true,
            markMissing: kinds.Contains("noprice") && r.NoPrice);
        var workCost = SummaryMoneyDisplay.Unit(r.UWcost, r.UWcostDiff, isPrice: false,
            markMissing: kinds.Contains("nowcost") && r.NowCost);
        var workSell = SummaryMoneyDisplay.Unit(r.UWsell, r.UWsellDiff, isPrice: false,
            markMissing: kinds.Contains("nowsell") && r.NowSell);
        var qty = NumberText.QtyText(r.Qty);
        var display=SetSummaryAmounts(new SummaryRow
        {
            Kind = "pos", IsOdd = odd, IsIndented = indented,
            SystemId = r.SystemId,
            PositionId = r.Ids.Count == 1 ? r.Ids[0] : 0,
            MemberIds = r.Ids.ToArray(),
            IsWork = r.Work,
            IsFact = r.Fact,
            HasKids = r.Kids,
            Name = r.Name,
            Unit = r.Unit,
            SupplierRaw = r.SupplierMixed ? "" : r.Supplier,
            SupplierMixed = r.SupplierMixed,
            QtyText = qty,
            QtyRaw = r.Ids.Count == 1 ? qty : "",
            CostUnitText = cost.Text,
            CostUnitRaw = cost.Raw,
            CostUnitTip = costTip,
            PriceUnitText = price.Text,
            PriceUnitRaw = price.Raw,
            PriceUnitTip = "Цена материала клиенту, независимо от наименования позиции",
            WorkCostText = workCost.Text,
            WorkCostRaw = workCost.Raw,
            WorkSellText = workSell.Text,
            WorkSellRaw = workSell.Raw,
            MarkupUnitCost = r.UWcost, MarkupText = SummaryMarkupText(r.UWcost, r.UWsell),
            NoCost = r.NoCost, NoPrice = r.NoPrice, NowCost = r.NowCost, NowSell = r.NowSell,
            CostMark = cost.Marked,
            PriceMark = price.Marked,
            WorkCostMark = workCost.Marked,
            WorkSellMark = workSell.Marked,
        }, r.MCost, r.MSell, r.WCost, r.WSell);
        return ApplySummaryRawSaleLabel(display,r.Ids.Count==1?r.OrdinarySaleCents:null,r.WSell);
    }

    // The one leaf formatter for actual and pending raw cents. Never change
    // canonical MSell, group/margin/contract calculations or editor originals.
    private static SummaryRow ApplySummaryRawSaleLabel(SummaryRow display,decimal? cents,decimal workSell)
    {
        if(cents is decimal amount)
        {
            display.MSellText=SumText(amount);
            if(workSell==0m)display.TotalSellText=display.MSellText;
        }
        return display;
    }

    /// <summary>Шапка системы / поставщика: суммы группы и цены, вписываемые во все строки.</summary>
    private static SummaryRow SummaryRowFromGroup(long systemId, string? supplierKey, string title,
        List<SummaryRec> items, SummaryGroupAccumulator amounts, bool collapsed)
    {
        var firstSupplier = items.Count == 0 ? "" : items[0].Supplier;
        var supplierMixed = items.Any(x => x.SupplierMixed || x.Supplier != firstSupplier);
        return SummaryRowWithGroupAmounts(new SummaryRow
        {
            Kind = "system",
            SystemId = systemId,
            SupplierGroupKey = supplierKey,
            MemberIds = items.SelectMany(x => x.Ids).ToArray(),
            Name = title,
            SupplierRaw = supplierMixed ? "" : firstSupplier,
            SupplierMixed = supplierMixed,
            QtyText = SummaryGroupCountText(items.Count),
            CollapseMark = collapsed ? "▸" : "▾",
        },amounts,items.Count);
    }

    // The full group and an exact removable aggregate share this formatter.
    // The supplied row is detached: never mutate its mounted header.
    private static SummaryRow SummaryRowWithGroupAmounts(SummaryRow row,SummaryGroupAccumulator amounts,int count)
    {
        static (string Text, string Raw, bool Uniform) Price(SummaryGroupAccumulator.UniformPrice price)
        {
            if (price.Value is decimal v)
                return (SummaryGroupRateText(v), Money.EditorText(v), true);
            return ("", "", price.IsUniform);
        }

        var cost = Price(amounts.MaterialUnitCost);
        var price = Price(amounts.MaterialUnitSell);
        var wcost = Price(amounts.WorkUnitCost);
        var wsell = Price(amounts.WorkUnitSell);
        static string Tip(string what, bool uniform, int n) =>
            $"Впишите {what} — получат все {n} строк этой группы" + (uniform ? "" : " (сейчас цены у них разные)");

        row.CostUnitText = cost.Text; row.CostUnitRaw = cost.Raw;
        row.CostUnitTip = Tip("закуп материала за ед.", cost.Uniform, count);
        row.PriceUnitText = price.Text; row.PriceUnitRaw = price.Raw;
        row.PriceUnitTip = Tip("цена клиенту за ед.", price.Uniform, count);
        row.WorkCostText = wcost.Text; row.WorkCostRaw = wcost.Raw;
        row.WorkCostTip = Tip("затраты на работу за ед.", wcost.Uniform, count);
        row.WorkSellText = wsell.Text; row.WorkSellRaw = wsell.Raw;
        row.WorkSellTip = Tip("розница работы за ед.", wsell.Uniform, count);
        row.NoCost = amounts.NoCost;
        row.NoPrice = amounts.NoPrice;
        row.NowCost = amounts.NowCost;
        row.NowSell = amounts.NowSell;
        return SetSummaryAmounts(row,amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell);
    }
    private static SummaryRow SetSummaryAmounts(SummaryRow row, decimal mCost, decimal mSell, decimal wCost, decimal wSell)
    {
        row.MCostText = SumText(mCost); row.MSellText = SumText(mSell);
        row.WCostText = SumText(wCost); row.WSellText = SumText(wSell);
        row.TotalCostText = SumText(mCost + wCost); row.TotalSellText = SumText(mSell + wSell);
        row.MatLegacyMargin = mSell - mCost; row.WorkLegacyMargin = wSell - wCost;
        (row.MatMarginText, row.MatMarginNeg) = SummaryMoneyDisplay.Margin(mCost, mSell);
        (row.WorkMarginText, row.WorkMarginNeg) = SummaryMoneyDisplay.Margin(wCost, wSell);
        return row;
    }

}
