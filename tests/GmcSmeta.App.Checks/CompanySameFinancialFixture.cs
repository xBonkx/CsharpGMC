using System.Reflection;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// KP and the two cost-tab group checks share the native parent/tab
// fixture and terminal receipt proof, including independent operand decoding.
internal static class CompanySameFinancialFixture
{
    private static SqlMaterialMarkupOriginal CompanySameOperand(SqlSectionIdentity owner,EstimateRow r,long procurement,double price)
    {
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        using var table=new System.Data.DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(double),typeof(string),typeof(string),typeof(string),typeof(double),typeof(string),
            typeof(long),typeof(double),typeof(long)];
        foreach(var type in types)table.Columns.Add("c"+table.Columns.Count,type);
        table.Rows.Add(owner.ProtocolEpoch,(long)r.SystemId,owner.ObjectId,r.Name,r.Unit,DBNull.Value,price,
            "KP","system",owner.Form,(double)r.PurchasePrice!.Value,DBNull.Value,procurement,DBNull.Value,(long)r.Id);
        using var reader=table.CreateDataReader();if(!reader.Read())throw new InvalidOperationException("Native operand missing");
        var identity=new SqlNoteWriteBaseline(reader,owner.ContractId,r.Id,schema32Fixture:true);
        return new(new SqlPurchasePriceOriginal(identity,V(price),V(null),SqlPositionNumericField.SalePrice),
            new SqlPurchasePriceOriginal(identity,V((double)r.PurchasePrice!.Value),V(null),SqlPositionNumericField.PurchasePrice),procurement,V(null))
            {Quantity=V(2d),WorkCost=V(null),WorkSell=V(null)};
    }

    internal static void CheckReadback(ScopedEnterHarness h,EstimateRow[] roots,Func<int,long> procurement,
        List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> history,bool materials=false,bool estimate=false,bool purchase=false)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        object? Member(object value,string name)=>value.GetType().GetProperty(name,flags)?.GetValue(value)??value.GetType().GetField(name,flags)?.GetValue(value);
        void Check(bool ok,string message){if(!ok)throw new InvalidOperationException("Company Same native "+message);}
        var parent=h.Get("_scopedEstimateFinancial")!;
        var mode=estimate?"estimate":materials?"materials":"summary";
        var tab=estimate?parent:h.Get(materials?"_scopedMaterialsFinancial":"_scopedSummaryFinancial")!;
        var displayed=(SqlFinancialGraphOriginal)Member(tab,"Original")!;
        var parentOriginal=(SqlFinancialGraphOriginal)Member(parent,"Original")!;
        var series=(SqlFinancialGraphCommand.FinancialRootSeries)Member(tab,"FinancialRoots")!;
        var parentSeries=(SqlFinancialGraphCommand.FinancialRootSeries)Member(parent,"FinancialRoots")!;
        var opening=(SqlEstimateIdentityOriginal)h.Get("_scopedEstimateIdentity")!;
        var journal=history.Select(w=>(w.Command.Adapter,w.Result.Receipt!)).ToArray();
        var cursor=new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version+2,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId);
        var events=journal.Select((w,i)=>SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(w.Item2,h.Cursor.ProtocolEpoch),
            w.Item2.OperationId,h.Session,h.Cursor.ProtocolEpoch,w.Item2.RequestFingerprint,h.Cursor.Version+i+1)).ToArray();
        var page=new SqlWriteFeedPage(cursor,events);
        // Fresh synthetic terminal reader: independent known 11/12 sale or
        // 6/7 plan rates, not reconstructed from a display or receipt payload.
        Check(roots.Length==4,"two independent pairs required by fixture");
        var firstIds=roots.Take(2).Select(r=>r.Id).ToHashSet();
        var field=purchase?"purchase_price":"price";
        double Rate(int id)=>firstIds.Contains(id)?(purchase?6d:11d):(purchase?7d:12d);
        SqlMaterialMarkupOriginal Terminal(EstimateRow row,long procurementId)=>CompanySameOperand(displayed.Identity,
            purchase?row with {PurchasePrice=(decimal)Rate(row.Id)}:row,procurementId,purchase?10d:Rate(row.Id));
        var actual=roots.ToDictionary(r=>(long)r.Id,r=>Terminal(r,procurement(r.Id)));
        var identities=opening.Rows.ToDictionary(p=>p.Key,p=>p.Value with {});
        var expected=displayed.Graph.Cells.ToDictionary(p=>p.Key,p=>p.Value);
        foreach(var r in roots)expected[new(SqlWriteEntity.Position,r.Id,field)]=SqlWriteValue.From(Rate(r.Id));
        var terminalGraph=new SqlLinkedFinancialGraph.Snapshot(displayed.Identity.ContractId,expected);
        string? refusal=null;int terms=0,ranges=0;
        SqlFinancialGraphCommand.FinancialIdentityLabelsRead? Read(IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> observed,SqlWriteFeedPage feed)=>
            SqlFinancialGraphCommand.AfterOwnFinancialMaterialGroups(displayed,series,opening,journal,identities,observed,h.Session,
                h.Cursor,feed,cursor,g=>{terms++;return SqlLinkedFinancialGraph.Same(g,terminalGraph);},
                ids=>{ranges++;return ids.OrderBy(p=>p.Position).SequenceEqual(roots.Select(r=>((long)r.Id,(long?)procurement(r.Id))));},
                parentOriginal,parentSeries,allowNumbers:false,refusal:s=>refusal=s);
        var proven=Read(actual,page);
        Check(proven is not null && terms==1 && ranges==1 &&
            SqlLinkedFinancialGraph.Same(proven.Original.Graph,terminalGraph) && SqlLinkedFinancialGraph.Same(proven.ParentOriginal.Graph,terminalGraph) &&
            proven.Operations.SetEquals(journal.Select(w=>w.Item2.OperationId)) &&
            actual.All(p=>SqlFinancialGraphCommand.SameFinancialRootOperands(p.Value,proven.Roots.Operands[p.Key])&&
                SqlFinancialGraphCommand.SameFinancialRootOperands(p.Value,proven.ParentRoots.Operands[p.Key])),
            "joint terminal parent/tab proof refused: "+refusal);
        var staleRoot=roots[2];
        var stale=new Dictionary<long,SqlMaterialMarkupOriginal>(actual)
            {[staleRoot.Id]=CompanySameOperand(displayed.Identity,staleRoot,procurement(staleRoot.Id),10d)};
        var wrongProc=new Dictionary<long,SqlMaterialMarkupOriginal>(actual)
            {[staleRoot.Id]=Terminal(staleRoot,procurement(roots[0].Id))};
        Check(Read(stale,page) is null && Read(wrongProc,page) is null &&
            Read(actual,new SqlWriteFeedPage(cursor,events.Take(1).ToArray())) is null,"stale rate, overlapping procurement or incomplete feed admitted");
        if(purchase)
        {
            var wrongFact=new Dictionary<long,SqlMaterialMarkupOriginal>(actual)
                {[staleRoot.Id]=actual[staleRoot.Id] with {Fact=SqlWriteValue.From(1d)}};
            Check(actual.Values.All(r=>r.Fact.Value is null && r.Sale.Price.MatchesNative(10d)) && Read(wrongFact,page) is null,
                "plan receipt admitted an actual invoice fact or changed customer price");
        }
        var capture=typeof(EstimateView).GetMethod("CaptureCellReadback",flags)!.Invoke(h.Page,null);
        Check(capture is not null&&Member(capture,"GroupSource") is {} group && ReferenceEquals(Member(group,"Basis"),tab) &&
            ReferenceEquals(Member(group,"Identity"),opening) && Equals(Member(group,"Mode"),mode),
            "actual joint complete group receipt source missing or not the exact native role");
        if(!estimate)Check(typeof(EstimateView).GetMethod("CaptureAddressedGroupRead",flags)!.Invoke(h.Page,[capture,parent,h.Cursor]) is not null,
            "actual joint addressed reader could not capture both native roots");
        Console.WriteLine("PASS exact terminal native A/B "+(estimate?"parent graph":"parent and tab graphs")+
            ", actual sparse capture, both receipts; stale rate/procurement/feed refused");
    }

    // Same native operand reader shape as SqlFinancialRootSeriesTests. Each
    // role owns its own immutable graph and independently decoded raw values.
    internal static Dictionary<(long,string),SqlScopedNumericCell> Install(ScopedEnterHarness h,
        SqlSectionIdentity owner,EstimateRow[] roots,Func<int,long> procurement,CostMaterialsData? materials=null,bool estimateOnly=false)
    {
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(bool estimate in estimateOnly?new[]{true}:new[]{true,false})
        {
            var graph=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            void Put(SqlWriteEntity entity,long id,string field,object? value)=>graph[new(entity,id,field)]=V(value);
            Put(SqlWriteEntity.Object,owner.ObjectId,"archived",false);
            Put(SqlWriteEntity.Contract,owner.ContractId,"name","KP");
            Put(SqlWriteEntity.Contract,owner.ContractId,"kind","kp");
            Put(SqlWriteEntity.Contract,owner.ContractId,"stage_of",null);
            Put(SqlWriteEntity.Contract,owner.ContractId,"form",owner.Form);
            Put(SqlWriteEntity.Contract,owner.ContractId,"smr_mode","sum");
            Put(SqlWriteEntity.Contract,owner.ContractId,"material_tag_id",null);
            var operands=new Dictionary<long,SqlMaterialMarkupOriginal>();
            foreach(var r in roots)
            {
                Put(SqlWriteEntity.System,r.SystemId,"contract_id",owner.ContractId);
                Put(SqlWriteEntity.System,r.SystemId,"stage_sys_src",null);
                Put(SqlWriteEntity.System,r.SystemId,"name","system");
                var operand=CompanySameOperand(owner,r,procurement(r.Id),10d);
                operands.Add(r.Id,operand);
                void P(string field,object? value)=>Put(SqlWriteEntity.Position,r.Id,field,value);
                P("system_id",(long)r.SystemId);P("parent_id",null);P("stage_src",null);P("out_of_kp",false);
                P("name",r.Name);P("unit",r.Unit);P("price",10d);P("purchase_price",(double)r.PurchasePrice!.Value);P("qty",2d);
                P("formulas",null);P("work_price",null);P("work_cost",null);P("work_sell",null);
                if(!estimate)
                {
                    var scoped=operand.Sale.Identity.WithNumericOwner(owner);
                    numbers.Add((r.Id,"price"),new(scoped,SqlPositionNumericField.SalePrice,V(10d),V(null)){GroupMaterialPriceOnly=true});
                    numbers.Add((r.Id,"purchase_price"),new(scoped,SqlPositionNumericField.PurchasePrice,V((double)r.PurchasePrice!.Value),V(null)){GroupMaterialPriceOnly=true});
                }
            }
            var original=new SqlFinancialGraphOriginal(h.Nonce,owner,new(owner.ContractId,graph))
                {EstimateCells=estimate,IndependentCompanyQuantities=new HashSet<long>()};
            var basis=Activator.CreateInstance(typeof(EstimateView).GetNestedType("ScopedFinancialBasis",BindingFlags.NonPublic)!,
                flags,null,[h.Cursor,original],null)!;
            basis=typeof(EstimateView).GetMethod("WithFinancialRootSeries",BindingFlags.Static|BindingFlags.NonPublic)!
                .Invoke(null,[basis,operands,CancellationToken.None,!estimate&&materials is not null])!;
            if(basis.GetType().GetProperty("FinancialRoots",flags)!.GetValue(basis) is not SqlFinancialGraphCommand.FinancialRootSeries series ||
                roots.Any(r=>!series.CanReserve(original,r.Id,"price")))
                throw new InvalidOperationException("Native company financial root capture refused fixture");
            if(estimate)
                h.Set("_scopedEstimateFinancial",basis);
            else if(materials is not null)
            {
                // The actual Materials Snapshot captures separate group-only
                // native operands and its existing exact markup publication.
                basis.GetType().GetProperty("GroupPrices",flags)!.SetValue(basis,numbers);
                var membership=SqlMaterialMarkupOriginal.Membership(roots.Select(r=>
                    new SqlMaterialMarkupOriginal.RootCoordinate(r.Id,r.SystemId,r.Name,r.Unit)).ToArray(),out var digest);
                var native=new SqlMaterialsSnapshotRead.Result(materials)
                    {Markup=new(operands,membership,digest),Graph=original.Graph,GraphRequested=true};
                var markup=typeof(EstimateView).GetMethod("ReadScopedMaterialsMarkup",BindingFlags.Static|BindingFlags.NonPublic)!
                    .Invoke(null,[native,materials,h.Cursor])??throw new InvalidOperationException("Native Materials markup capture refused");
                h.Set("_scopedMaterialsMarkup",markup);
                h.Set("_scopedMaterialsFinancial",basis);
            }
            else
            {
                h.Set("_scopedSummaryFinancial",basis);
                h.Set("_scopedSummaryPlans",series.Operands);
            }
        }
        return numbers;
    }

}
