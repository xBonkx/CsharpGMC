using System.Data;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Detached exact group oracle for the existing two-process real WPF harness.
// This helper never opens an editor, prepares a command or writes to SQL.
internal sealed class RuntimeGroupedSummaryTwoWpfClientsChecks
{
    internal const string Database="GmcSmetaPilot_Test_Dot_GroupWorkPeerWpfProofNight_20261227",Deployment="ee77d9c268d14a46980df101e0b73335";
    internal static readonly Guid DatabaseGuid=Guid.Parse("6cdd147c-34ae-494b-a3cd-7e3466a117e5"),Epoch=Guid.Parse("d7c5f5c7-c77a-4802-84b9-7361afbbf7d8");
    internal const long SystemA=42949,SystemB=42950;
    internal const string Positions="71124,71125,71126,71127,71128,71129,71130,71131";
    private static readonly long[] A=[71124,71125,71126,71127],B=[71128,71129,71130,71131];
    internal static IReadOnlyList<long> Members(long system)=>system==SystemA?A:system==SystemB?B:throw new InvalidOperationException("Unknown exact group system");
    private static SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    internal static void RequireSelectors()
    {
        var expected=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["GMC_FINANCIAL_ROOT_CONCURRENT_WPF"]="1",["GMC_FINANCIAL_ROOT_CONCURRENT_WPF_GROUP_WORK"]="1",
            ["GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS"]=Positions
        };
        Need(expected.All(x=>Environment.GetEnvironmentVariable(x.Key)==x.Value)&&!Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
            name.StartsWith("GMC_FINANCIAL_ROOT_CONCURRENT_",StringComparison.OrdinalIgnoreCase)&&!expected.ContainsKey(name)&&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))),"clean exact grouped peer selectors required");
    }
    internal const string FreshSql="""
        SELECT CASE WHEN (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)=0
          AND EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.id=30072 AND c.kind=N'kp' AND c.locked=0 AND c.company_id IS NULL
            AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_sum IS NULL AND c.smr_mode=N'pos'
            AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id))
          AND (SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=30072)=20
          AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=30072)=47
          AND (SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id IN(42949,42950))=8
          AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=30072
              AND ((p.system_id=42949 AND p.id BETWEEN 71124 AND 71127) OR (p.system_id=42950 AND p.id BETWEEN 71128 AND 71131))
              AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.area_manual IS NULL AND p.qty>0
              AND p.work_cost IS NULL AND p.work_sell IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.positions r WHERE r.parent_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions r WHERE r.stage_src=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.procurement r WHERE r.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines r WHERE r.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines r WHERE r.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.movements r WHERE r.position_id=p.id))=8
          THEN 1 ELSE 0 END;
        """;
    internal static bool ExactBaseline(SqlLinkedFinancialGraph.Snapshot graph)=>graph.HasCompleteNativeSnapshot&&!graph.HasOtherContract&&
        A.Concat(B).All(id=>graph.Cells.TryGetValue(Target(id,"work_cost"),out var cost)&&cost.Value is null&&
            graph.Cells.TryGetValue(Target(id,"work_sell"),out var sell)&&sell.Value is null&&
            graph.Cells.TryGetValue(Target(id,"qty"),out var qty)&&qty.Value is double q&&q>0d);

    // Preserve all raw owner/system/position fields besides the eight selected
    // work fields; those are independently compared by the full linked graph.
    internal static string NativeOtherDigest(SqlConnection conn,SqlTransaction tx,int document)
    {
        using var sql=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.locked=0 AND c.company_id IS NULL
                AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_sum IS NULL AND c.smr_mode=N'pos'
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
            SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,
                (SELECT COUNT_BIG(*) FROM dbo.positions x WHERE x.parent_id=p.id) children,
                (SELECT COUNT_BIG(*) FROM dbo.positions x WHERE x.stage_src=p.id) copies,
                (SELECT COUNT_BIG(*) FROM dbo.procurement x WHERE x.position_id=p.id) procure,
                (SELECT COUNT_BIG(*) FROM dbo.act_lines x WHERE x.position_id=p.id) acts,
                (SELECT COUNT_BIG(*) FROM dbo.shipment_lines x WHERE x.position_id=p.id) issues,
                (SELECT COUNT_BIG(*) FROM dbo.movements x WHERE x.position_id=p.id) moves
            FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND s.id IN(42949,42950) ORDER BY s.id,p.id;
            """,conn,tx);
        sql.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
        using var r=sql.ExecuteReader();
        return SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            int[] counts=[1,20,47,8];
            for(int set=0;set<counts.Length;set++)
            {
                int rows=0;writer.Write(r.FieldCount);
                while(r.Read())
                {
                    writer.Write(true);rows++;
                    long id=set==2?r.GetInt64(r.GetOrdinal("id")):0;
                    for(int i=0;i<r.FieldCount;i++)
                    {
                        string name=r.GetName(i);writer.Write(name);
                        bool selected=set==2&&(name=="work_cost"&&A.Contains(id)||name=="work_sell"&&B.Contains(id));
                        writer.Write(selected);if(!selected)SqlNativeValueWitness.WriteEvidence(writer,r,i);
                    }
                }
                writer.Write(false);Need(rows==counts[set],"native row set changed");
                Need(r.NextResult()==(set<counts.Length-1),"native result set changed");
            }
        });
    }
    internal static bool ExactIntent(SqlWritePreparedCommand cmd,long system,string field,double? before,double? after)
    {
        var ids=Members(system);
        return (system==SystemA&&field=="work_cost"||system==SystemB&&field=="work_sell")&&
            cmd.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummarySaleJournalProof:true,IsOwnedSummarySystemWorkGroup:true} number&&
            number.MatchesOwnedGroupComposition(ids)&&cmd.Intent.AtomicGroupId is not null&&cmd.Intent.Changes.Count==ids.Count&&
            cmd.Intent.Changes.Select(c=>c.Target.Id).SequenceEqual(ids)&&cmd.Intent.Changes.All(c=>c.Target==Target(c.Target.Id,field)&&
                c.Expected.MatchesNative(before)&&c.Desired.MatchesNative(after));
    }
    internal static bool ExactReceipt(SqlWritePreparedCommand cmd,SqlWriteExecutionResult result,long system,string field,double? before,double? after)=>
        ExactIntent(cmd,system,field,before,after)&&SqlWriteReceipt.IsConfirmed(cmd.Intent.ClientSessionId,cmd.Intent,result)&&
        result.Receipt is {} own&&own.Changes.SequenceEqual(cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));

    private readonly FrameworkElement panel;
    private readonly IReadOnlyDictionary<(decimal?,decimal?),CostSummaryData> frames;
    private readonly Dictionary<long,(string Cost,string Sell)> leafUnits,groupUnits;
    internal DataGrid Grid {get;}
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("GROUP_WORK_PEER: "+why);}
    private EstimateView.SummaryRow Row(long id)=>Grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow&&r.PositionId==id);
    internal EstimateView.SummaryRow Header(long system)=>Grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==system);
    internal RuntimeGroupedSummaryTwoWpfClientsChecks(EstimateView page,CostSummaryData opened,SqlLinkedFinancialGraph.Snapshot native)
    {
        panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;Grid=(DataGrid)panel.FindName("SummaryGrid");
        Need(opened.Rows.Count==47&&ExactBaseline(native)&&new[]{SystemA,SystemB}.All(s=>Header(s).MemberIds.SequenceEqual(Members(s)))&&
            !Grid.Columns.Single(c=>c.SortMemberPath=="w_ucost").IsReadOnly&&!Grid.Columns.Single(c=>c.SortMemberPath=="w_usell").IsReadOnly,"exact mounted full group composition");
        foreach(var system in new[]{SystemA,SystemB})foreach(var id in Members(system))
        {
            var r=Row(id);var x=opened.Rows.Single(x=>x.Id==id);
            Need(r is {Kind:"pos",IsFact:false,IsWork:false,HasKids:false,IsTransport:false,SupplierGroupKey:null,MemberIds:[var physical]}&&id==physical&&
                x.SystemId==system&&x.NowCost&&x.NowSell&&x.ProcurementIdentityKnown&&x.NativeProcurementId is null&&!x.Fact&&!x.Kids&&!x.Work&&x.FactPrice is null&&x.ComponentCost==0m&&
                native.Cells[Target(id,"qty")].Value is double q&&x.Qty==Money.FromDouble(q),"reviewed native plain group member not available");
        }
        leafUnits=A.Concat(B).ToDictionary(id=>id,id=>(Row(id).PreviewWorkCostText,Row(id).PreviewWorkSellText));
        groupUnits=new[]{SystemA,SystemB}.ToDictionary(s=>s,s=>(Header(s).PreviewWorkCostText,Header(s).PreviewWorkSellText));
        CostSummaryData Frame(decimal? a,decimal? b)=>opened with{Rows=opened.Rows.Select(r=>
        {
            if(A.Contains(r.Id)&&a is decimal cost)r=r with{UWcost=cost,WCost=Money.Amount(r.Qty,cost,MidpointRounding.ToEven),NowCost=false};
            if(B.Contains(r.Id)&&b is decimal sell)r=r with{UWsell=sell,WSell=Money.Amount(r.Qty,sell,MidpointRounding.ToEven),NowSell=false};
            return r;
        }).ToArray()};
        frames=new (decimal?,decimal?)[]{(null,null),(7m,null),(null,8m),(7m,8m)}.ToDictionary(x=>x,x=>Frame(x.Item1,x.Item2));
    }
    private static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>[row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,
        row.ShownMoney.Value.WCostText,row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];
    internal bool Exact(decimal? a,decimal? b,bool pending,CostSummaryData? published,bool report=false)
    {
        if(!Grid.IsVisible||!frames.TryGetValue((a,b),out var expected))return false;
        bool ok=true;
        foreach(var system in new[]{SystemA,SystemB})
        {
            decimal? rate=system==SystemA?a:b;var ids=Members(system);
            foreach(var id in ids)
            {
                var row=Row(id);var x=expected.Rows.Single(r=>r.Id==id);var units=leafUnits[id];
                if(rate is decimal value)
                {
                    string text=SummaryMoneyDisplay.Unit(value,false,false).Text;
                    units=system==SystemA?(text,units.Sell):(units.Cost,text);
                }
                bool same=Paint(row).SequenceEqual(Values(x.MCost,x.MSell,x.WCost,x.WSell))&&row.PreviewWorkCostText==units.Cost&&row.PreviewWorkSellText==units.Sell;
                if(report&&!same)Console.WriteLine($"GROUP_PEER_LEAF_MISMATCH id={id} got={string.Join('|',Paint(row))}/{row.PreviewWorkCostText}/{row.PreviewWorkSellText} expected={string.Join('|',Values(x.MCost,x.MSell,x.WCost,x.WSell))}/{units.Cost}/{units.Sell}");
                ok&=same;
            }
            var header=Header(system);var rows=expected.Rows.Where(r=>ids.Contains(r.Id)).ToArray();var headerUnits=groupUnits[system];
            if(rate is decimal val)headerUnits=system==SystemA?(Money.Format(val),headerUnits.Sell):(headerUnits.Cost,Money.Format(val));
            var want=Values(rows.Sum(r=>r.MCost),rows.Sum(r=>r.MSell),rows.Sum(r=>r.WCost),rows.Sum(r=>r.WSell));
            bool sameHeader=header.MemberIds.SequenceEqual(ids)&&Paint(header).SequenceEqual(want)&&header.PreviewWorkCostText==headerUnits.Cost&&header.PreviewWorkSellText==headerUnits.Sell;
            if(report&&!sameHeader)Console.WriteLine($"GROUP_PEER_HEADER_MISMATCH system={system} got={string.Join('|',Paint(header))}/{header.PreviewWorkCostText}/{header.PreviewWorkSellText} expected={string.Join('|',want)}/{headerUnits.Cost}/{headerUnits.Sell}");ok&=sameHeader;
        }
        var amounts=CostSummaryAmounts.Calculate(expected);var total=Grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
        var totals=Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell);
        bool sameTotal=Paint(total).SequenceEqual(totals);if(report&&!sameTotal)Console.WriteLine($"GROUP_PEER_FOOTER_MISMATCH got={string.Join('|',Paint(total))} expected={string.Join('|',totals)}");ok&=sameTotal;
        (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
            ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
        foreach(var (name,value) in tiles)
        {
            var tile=panel.FindName(name) as TextBlock;bool same=tile is {IsVisible:true}&&tile.Text==Money.Format(value);
            if(report&&!same)Console.WriteLine($"GROUP_PEER_TILE_MISMATCH {name}: {tile?.Text} expected {Money.Format(value)}");ok&=same;
        }
        if(!pending)
        {
            bool dto=PublishedExact(a,b,published);
            if(report&&!dto)Console.WriteLine("GROUP_PEER_PUBLISHED_DTO_MISMATCH");ok&=dto;
        }
        return ok;
    }
    internal bool PublishedExact(decimal? a,decimal? b,CostSummaryData? published)=>
        frames.TryGetValue((a,b),out var expected)&&published is not null&&published.Rows.Count==expected.Rows.Count&&
        expected.Rows.All(x=>published.Rows.SingleOrDefault(r=>r.Id==x.Id) is {} actual&&
            actual.UWcost==x.UWcost&&actual.UWsell==x.UWsell&&actual.WCost==x.WCost&&actual.WSell==x.WSell&&actual.Qty==x.Qty&&
            actual.MCost==x.MCost&&actual.MSell==x.MSell&&actual.ProcurementIdentityKnown==x.ProcurementIdentityKnown&&actual.NativeProcurementId==x.NativeProcurementId);
}
