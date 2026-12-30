using System.Data;
using System.Globalization;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Series=GmcSmeta.Core.Db.SqlFinancialGraphCommand.FinancialRootSeries;

namespace GmcSmeta.App.Checks;

// Exact Twin retained-root fixture; all mutations are submitted only by the
// existing two-window WPF orchestration, not by this native test oracle.
internal sealed class RuntimeTwinTwoWpfClientsChecks
{
    internal const long A=57957,B=57973;
    internal const int Document=20066;
    internal const decimal ABefore=2m,AAfter=3m,AStale=4m,BBefore=1716m,BAfter=1720m;
    internal static string Database(bool stale)=>"GmcSmetaPilot_TxMeasure_20261228ConcurrentTwin"+(stale?"Stale2":"Independent3");
    internal static Guid DatabaseGuid(bool stale)=>Guid.Parse(stale?"8c9cc0b4-6619-4f23-8333-0b9910b705e3":"7e6b974a-810e-4aa6-aea7-786f387cab81");
    internal static string Deployment(bool stale)=>stale?"09d1e0633ac94e46aab51a71eb1587a5":"08f2fa1025dd4215a39842a0ae1bae53";
    internal static Guid Epoch(bool stale)=>Guid.Parse(stale?"7010598f-a283-43ed-b1dd-7695fdcd8bf6":"66f853fe-0f46-4f13-9872-c71d2b9a60ac");
    internal const string Positions="57957,57973";
    internal const string FreshSql="""
        SELECT CASE WHEN (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)=0
          AND EXISTS(SELECT 1 FROM dbo.contracts WHERE id=20066 AND company_id>0 AND locked=0 AND stage_of IS NULL
            AND agreement_id IS NULL AND base_contract_id IS NULL AND kind=N'kp')
          AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            JOIN (VALUES(57957,34791,2.0,115059.0,69035.4),(57973,55188,1.0,1716.0,858.0)) q(id,catalog,qty,price,planned_price) ON p.id=q.id
            WHERE p.system_id=32560 AND s.contract_id=20066 AND p.catalog_item_id=q.catalog
              AND p.qty=q.qty AND p.price=q.price AND p.purchase_price=q.planned_price AND p.parent_id IS NULL
              AND p.stage_src IS NULL AND p.area_manual IS NULL AND p.out_of_kp=0 AND p.formulas=N'{}'
              AND (SELECT COUNT_BIG(*) FROM dbo.procurement r WHERE r.position_id=p.id)=1
              AND NOT EXISTS(SELECT 1 FROM dbo.procurement r WHERE r.position_id=p.id AND r.cost_price IS NOT NULL)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions r WHERE r.parent_id=p.id OR r.stage_src=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines r WHERE r.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines r WHERE r.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.movements r WHERE r.position_id=p.id))=2
        THEN 1 ELSE 0 END;
        """;
    private static readonly long[] PairIds=[A,B];
    private static readonly long[] TripleIds=[A,B,RuntimeTwinThreeWpfClientsChecks.C];
    private readonly long[] ids;
    private static SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    private readonly SqlFinancialGraphOriginal original;
    private readonly Series series;
    private readonly Series.Reservation quantity,staleQuantity,sale;
    private readonly Series.Reservation? purchase;
    private readonly object?[][] procurement;
    private RuntimeTwinTwoWpfClientsChecks(SqlFinancialGraphOriginal original,Series series,object?[][] procurement,bool triple)
    {
        this.original=original;this.series=series;this.procurement=procurement;ids=triple?TripleIds:PairIds;
        quantity=Reserve(A,"qty",AAfter);staleQuantity=Reserve(A,"qty",AStale);sale=Reserve(B,"price",BAfter);
        if(series.ReservationScope(original,quantity) is not {} aScope||series.ReservationScope(original,sale) is not {} bScope||
            aScope.ConflictsWith(bScope)||series.ReservationScope(original,staleQuantity) is not {} staleScope||!aScope.ConflictsWith(staleScope))
            throw new InvalidOperationException("Twin native root reservations must be disjoint for different rows and exclusive for same quantity");
        // Prove all finite oracle states before either role can submit a write.
        foreach(var (a,b) in new[]{(ABefore,BBefore),(AAfter,BBefore),(ABefore,BAfter),(AAfter,BAfter),(AStale,BBefore)})
            _=Expected(a,b);
        if(triple)
        {
            purchase=Reserve(RuntimeTwinThreeWpfClientsChecks.C,"purchase_price",RuntimeTwinThreeWpfClientsChecks.CAfter);
            if(series.ReservationScope(original,purchase) is not {} cScope||aScope.ConflictsWith(cScope)||bScope.ConflictsWith(cScope))
                throw new InvalidOperationException("Twin third retained root must have an independently reserved native purchase scope");
            // Every legal combination of the three exact receipts is checked
            // before starting any input, including all partial inverses.
            foreach(var a in new[]{ABefore,AAfter})foreach(var b in new[]{BBefore,BAfter})
                foreach(var c in new[]{RuntimeTwinThreeWpfClientsChecks.CBefore,RuntimeTwinThreeWpfClientsChecks.CAfter})_=Expected(a,b,c);
        }
    }
    private Series.Reservation Reserve(long id,string field,decimal value)=>
        series.TryProject(original,id,field,value.ToString(CultureInfo.InvariantCulture),null,out var ticket)?ticket:
            throw new InvalidOperationException("Twin native literal not admitted by the same financial root series");
    internal SqlLinkedFinancialGraph.Snapshot Graph=>original.Graph;
    internal static RuntimeTwinTwoWpfClientsChecks Capture(SqlConnection conn,SqlTransaction tx,string nonce,Guid epoch,bool triple=false)
    {
        var ids=triple?TripleIds:PairIds;
        var original=SqlFinancialGraphOriginal.Capture(conn,tx,Document,nonce,estimateCells:true);
        var rows=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,Document,ids,snapshotRead:true,includeQuantity:true,includeWork:true).ToDictionary(r=>r.PositionId);
        if(original.Identity.ProtocolEpoch!=epoch||original.Identity.ContractId!=Document||original.Identity.CompanyId is not >0||
            original.Identity.Locked||original.Graph.HasOtherContract||rows.Count!=ids.Length||
            !Exact(rows[A],32560,34791,2d,115059d,69035.4d)||!Exact(rows[B],32560,55188,1d,1716d,858d)||
            triple&&(!Exact(rows[RuntimeTwinThreeWpfClientsChecks.C],32559,685,2d,6690d,3990d)||rows[RuntimeTwinThreeWpfClientsChecks.C].ProcurementId!=4231)||
            Series.Capture(original,rows) is not {} series)
            throw new InvalidOperationException("Twin exact ordinary retained native roots required");
        foreach(var row in rows.Values)
            SqlFinancialGraphCommand.RequireIndependentCompanyRow(conn,tx,original.Identity,row.PositionId,retainedRootPlan:row.ProcurementId);
        var procurement=ReadProcurement(conn,tx,ids);
        if(procurement.Length!=ids.Length||!procurement.Select(p=>Convert.ToInt64(p[0])).SequenceEqual(ids.Order()))
            throw new InvalidOperationException("Twin exact selected retained procurement rows required");
        return new(original,series,procurement,triple);
        static bool Exact(SqlMaterialMarkupOriginal r,long system,long catalog,double qty,double price,double plan)=>
            r.ProcurementId is >0&&r.Fact.Value is null&&r.Quantity?.MatchesNative(qty)==true&&r.Sale.Price.MatchesNative(price)&&
            r.Plan.Price.MatchesNative(plan)&&r.Sale.Identity.SystemId==system&&r.Sale.Identity.CatalogId.MatchesNative(catalog)&&
            r.Plan.Formulas.MatchesNative("{}");
    }
    private IEnumerable<Series.Reservation> Changes(decimal? a,decimal? b,decimal? c=null)
    {
        if(a!=ABefore)yield return a==AAfter?quantity:a==AStale?staleQuantity:throw new InvalidOperationException("Unexpected Twin qty proposal");
        if(b!=BBefore)yield return b==BAfter?sale:throw new InvalidOperationException("Unexpected Twin sale proposal");
        if(c is not null&&c!=RuntimeTwinThreeWpfClientsChecks.CBefore)
            yield return c==RuntimeTwinThreeWpfClientsChecks.CAfter&&purchase is not null?purchase:throw new InvalidOperationException("Unexpected Twin purchase proposal");
    }
    private static SqlWriteChange Map(Series.Reservation ticket)=>new(Target(ticket.Position,"formulas"),ticket.Before.Plan.Formulas,ticket.After.Plan.Formulas);
    internal SqlLinkedFinancialGraph.Snapshot Expected(decimal? a,decimal? b,decimal? c=null)
    {
        var graph=Graph;
        // Each protected financial operation owns its exact two-cell edge.
        // Two independent roots commute, but must not be submitted as one
        // four-cell edge; pristine restoration has no edge at all.
        foreach(var change in Changes(a,b,c))graph=graph.ProjectCells([change.Change,Map(change)]);
        return graph;
    }
    internal bool NativeExact(SqlConnection conn,SqlTransaction tx,decimal? a,decimal? b,decimal? c=null)
    {
        if((purchase is null)!=(c is null))return false;
        var rows=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,Document,ids,snapshotRead:true,includeQuantity:true,includeWork:true).ToDictionary(r=>r.PositionId);
        var changed=Changes(a,b,c).ToDictionary(r=>r.Position,r=>r.After);
        var current=SqlFinancialGraphOriginal.Capture(conn,tx,Document,original.FixtureNonce,estimateCells:true);
        return current.Identity==original.Identity&&SqlLinkedFinancialGraph.Same(Expected(a,b,c),current.Graph)&&
            rows.Count==ids.Length&&ids.All(id=>rows.TryGetValue(id,out var actual)&&SqlFinancialGraphCommand.SameFinancialRootOperands(changed.GetValueOrDefault(id)??series.Operands[id],actual))&&
            RuntimePhysicalInputChecks.SameClickProcurement(procurement,ReadProcurement(conn,tx,ids));
    }
    private static object?[][] ReadProcurement(SqlConnection conn,SqlTransaction tx,long[] ids)=>RuntimePhysicalInputChecks.ClickCommitProcurement(conn,tx,Document,ids);
    internal bool Intent(SqlWritePreparedCommand cmd,long id,string field,decimal value)
    {
        var proposal=id==A&&field=="qty"?(value==AAfter?quantity:value==AStale?staleQuantity:null):id==B&&field=="price"&&value==BAfter?sale:
            id==RuntimeTwinThreeWpfClientsChecks.C&&field=="purchase_price"&&value==RuntimeTwinThreeWpfClientsChecks.CAfter?purchase:null;
        return proposal is not null&&cmd.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}&&cmd.Intent.Changes.Count==2&&
            cmd.Intent.Changes.Contains(proposal.Change)&&cmd.Intent.Changes.Contains(Map(proposal));
    }
    internal EstimateDocument Model(EstimateDocument source,decimal a,decimal b)
    {
        var edits=Changes(a,b).Select(r=>new EstimateEditPreview.Edit((int)r.Position,r.Field,r.Input){FinancialReservation=r}).ToArray();
        return edits.Length==0?source:EstimateEditPreview.TryCreate(source,edits)??throw new InvalidOperationException("Missing canonical Twin totals oracle");
    }
}
