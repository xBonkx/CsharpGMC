using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// The two-process harness owns startup, barriers, hold and real WPF gestures.
// This detached fixture oracle only describes the native company Summary view.
internal sealed class RuntimeCompanySummaryTwoWpfClientsChecks
{
    internal const long A=15866,B=15867;
    private readonly FrameworkElement panel;
    private readonly CostSummaryData opened;
    private readonly long sellRoot;
    private readonly IReadOnlyDictionary<(decimal?,decimal?),CostSummaryData> frames;
    private readonly HashSet<string> marks;
    private readonly long[] members;
    internal DataGrid Grid { get; }
    internal RuntimeCompanySummaryTwoWpfClientsChecks(EstimateView page,CostSummaryData native,HashSet<string> chosen,bool sameRoot=false,bool stale=false)
    {
        sellRoot=sameRoot?A:B;
        panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        Grid=(DataGrid)panel.FindName("SummaryGrid");
        // The caller proved the missing-only view is off. Selected menu kinds
        // remain required, but do not paint missing sibling units in a preview.
        opened=native;marks=SummaryMoneyDisplay.ActiveMarkKinds(false,chosen);
        Need(opened.Rows.Count==616&&chosen.Contains("nowcost")&&chosen.Contains("nowsell"),"exact company Summary opening");
        foreach(var id in new[]{A,B})
        {
            var row=Row(id);
            var original=opened.Rows.Single(r=>r.Id==id);
            Need(row is {Kind:"pos",IsFact:false,HasKids:false,IsTransport:false,SupplierGroupKey:null,MemberIds:[var physical]}&&
                physical==id&&!row.IsWork&&original.SystemId==1640&&original.Qty==1m&&original.NowCost&&original.NowSell,
                "reviewed native singleton work row unavailable");
        }
        var header=Grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==1640);
        members=header.MemberIds.ToArray();
        Need(members.Length==616&&members.Distinct().Count()==616&&members.Contains(A)&&members.Contains(B),"exact company system group");
        Need(!Grid.Columns.Single(c=>c.SortMemberPath=="w_ucost").IsReadOnly&&!Grid.Columns.Single(c=>c.SortMemberPath=="w_usell").IsReadOnly,
            "actual work unit editors not available");
        var values=stale?new (decimal?,decimal?)[]{(null,null),(7m,null),(8m,null)}:
            new (decimal?,decimal?)[]{(null,null),(7m,null),(null,8m),(7m,8m)};
        frames=values.ToDictionary(x=>x,x=>Frame(x.Item1,x.Item2));
    }
    private static void Need(bool condition,string error)
    {if(!condition)throw new InvalidOperationException("COMPANY_SUMMARY_PEER: "+error);}
    internal EstimateView.SummaryRow Row(long id)=>Grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow&&r.PositionId==id);
    internal static string Column(string field)=>field=="work_cost"?"w_ucost":"w_usell";
    private CostSummaryData Frame(decimal? a,decimal? b)
    {
        // Independent expected values for the reviewed qty=1, NULL rates.
        // SQL NULL remains a missing unit, never a zero saved in a position.
        return opened with{Rows=opened.Rows.Select(r=>
        {
            if(r.Id==A&&a is decimal cost)
                r=r with{UWcost=cost,WCost=Money.Amount(r.Qty,cost,MidpointRounding.ToEven),NowCost=false};
            if(r.Id==sellRoot&&b is decimal sell)
                r=r with{UWsell=sell,WSell=Money.Amount(r.Qty,sell,MidpointRounding.ToEven),NowSell=false};
            return r;
        }).ToArray()};
    }
    private static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>
        [row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,row.ShownMoney.Value.WCostText,
         row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];

    internal bool Exact(decimal? a,decimal? b,bool pending,long own,Action<string,bool>? observe=null)
    {
        bool Check(string category,bool equal){observe?.Invoke(category,equal);return equal;}
        if(!Check("grid_visible",Grid.IsVisible))return false;
        if(!frames.TryGetValue((a,b),out var expected)){observe?.Invoke("frame_available",false);return false;}
        observe?.Invoke("frame_available",true);
        foreach(var id in new[]{A,B})
        {
            var native=expected.Rows.Single(r=>r.Id==id);var row=Row(id);
            var held=pending&&own==id;
            var cost=SummaryMoneyDisplay.Unit(native.UWcost,false,false,markMissing:held&&marks.Contains("nowcost")&&native.NowCost).Text;
            var sell=SummaryMoneyDisplay.Unit(native.UWsell,false,false,markMissing:held&&marks.Contains("nowsell")&&native.NowSell).Text;
            if(!Check(id==A?"row_a_unit":"row_b_unit",row.PreviewWorkCostText==cost&&row.PreviewWorkSellText==sell)||
                !Check(id==A?"row_a_amount":"row_b_amount",Paint(row).SequenceEqual(Values(native.MCost,native.MSell,native.WCost,native.WSell))))return false;
        }
        var group=Grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsSystemHeader&&r.SystemId==1640);
        var rows=expected.Rows.Where(r=>members.Contains(r.Id)).ToArray();
        if(!Check("system_amount",group is not null&&Paint(group).SequenceEqual(Values(rows.Sum(r=>r.MCost),rows.Sum(r=>r.MSell),rows.Sum(r=>r.WCost),rows.Sum(r=>r.WSell)))))return false;
        var amounts=CostSummaryAmounts.Calculate(expected);
        var total=Grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsTotalRow);
        (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
            ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),
            ("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
        return Check("total_amount",total is not null&&Paint(total).SequenceEqual(Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell)))&&
            Check("tiles",tiles.All(v=>Check(v.Item1,panel.FindName(v.Item1) is TextBlock value&&value.IsVisible&&value.Text==Money.Format(v.Item2))));
    }
}
