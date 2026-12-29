using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class SummaryEnterChecks
{
    internal static void CheckWaitingInput() => Scenario("kp",waitingText:true);

    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_SUMMARY_SAME_GROUP_OWN_READ") is "1" or "suppliers" or "markup" or "company-suppliers")
        {
            var scenario=Environment.GetEnvironmentVariable("GMC_SUMMARY_SAME_GROUP_OWN_READ");
            Scenario("same",sameGroupRead:true,sameGroupSuppliers:scenario is "suppliers" or "company-suppliers",sameGroupMarkup:scenario=="markup",sameGroupCompany:scenario=="company-suppliers");
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_SUMMARY_FINAL_DISCOUNT_CHECK") == "1")
        {
            SummaryContractPreviewPublicationChecks.RunFinalDiscount();
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_SUMMARY_GROUP_WORK_HELD") is "1" or "sell")
        {
            SummaryGroupedWorkEnterChecks.Run();
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_SUMMARY_RETURN_NEXT_INPUT") is "1" or "escape" or "unknown" or "same" or "peer" or "visit" or "filter" or "conflict" or "receipt" or "stale" or "price" or "price-stale" or "price-escape" or "price-unknown" or "price-b-stale" or "price-same" or "qty-next" or "price-qty-next" or "price-qty-escape" or "price-qty-unknown")
        {
            Scenario("kp",discardDraft:true,returnedNext:Environment.GetEnvironmentVariable("GMC_SUMMARY_RETURN_NEXT_INPUT"));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_TAB_DRAFT_CHECK") == "1")
        {
            Scenario("kp",discardDraft:true);
            return;
        }
        SummaryTotalsReturnChecks.Run();
        Scenario("kp",workRead:"w_usell"); Scenario("kp",workRead:"m_uprice");
        Scenario("kp",discardDraft:true);
        Scenario("kp",failedDraft:true);Scenario("kp",failedDraft:true,draftUnknown:true);
        Scenario("kp",precise:"qty"); Scenario("kp",precise:"price"); Scenario("kp");
        Scenario("sup");
        Scenario("kp",false); Scenario("kp",true);
        Scenario("kp",false,sameRoot:true); Scenario("kp",true,sameRoot:true);
        Scenario("kp",false,quantityFirst:true); Scenario("kp",true,quantityFirst:true);
        Scenario("kp",false,true); Scenario("kp",true,true);
        Scenario("kp",false,true,sameRoot:true); Scenario("kp",true,true,sameRoot:true);
        Scenario("kp",false,true,saleFirst:true); Scenario("kp",true,true,saleFirst:true);
        Scenario("kp",false,true,sameRoot:true,returnToKp:true); Scenario("kp",false,true,saleFirst:true,returnToKp:true);
        Scenario("kp",false,sameRoot:true,returnToSummary:true);
        Scenario("kp",true,quantityFirst:true,returnToSummary:true);
        Scenario("kp",false,sameRoot:true,returnToSummary:true,returnBeforeLocal:true);
        Scenario("kp",true,quantityFirst:true,returnToSummary:true,returnBeforeLocal:true);
        Scenario("kp",false,true,sameRoot:true,returnToKp:true,returnBeforeLocal:true);
        Scenario("kp",true,true,saleFirst:true,returnToKp:true,returnBeforeLocal:true);
        Scenario("kp",false,true,sameRoot:true,thirdMaterials:true);
        Scenario("kp",true,true,saleFirst:true,thirdMaterials:true,returnBeforeLocal:true);
        Scenario("kp",true,true,sameRoot:true,thirdMaterials:true,thirdConflict:true);
        Scenario("kp",false,sameRoot:true,thirdMaterials:true);
        Scenario("kp",true,quantityFirst:true,thirdMaterials:true,returnBeforeLocal:true);
        Scenario("kp",true,sameRoot:true,thirdMaterials:true,thirdConflict:true);
        Scenario("kp",false,true,sameRoot:true,thirdInput:true);
        Scenario("kp",false,true,saleFirst:true,thirdInput:true,thirdPrepared:true);
        Scenario("kp",true,true,sameRoot:true,thirdInput:true,thirdFault:1);
        Scenario("kp",true,true,saleFirst:true,thirdInput:true,thirdFault:2);
        Scenario("kp",false,true,sameRoot:true,thirdInput:true,thirdQty:true,fourthInput:true);
        Scenario("kp",false,true,saleFirst:true,thirdInput:true,thirdQty:true,fourthInput:true,thirdPrepared:true);
        Scenario("kp",true,true,sameRoot:true,thirdInput:true,thirdQty:true,thirdFault:1);
        Scenario("kp",true,true,saleFirst:true,thirdInput:true,thirdQty:true,thirdFault:2);
        Scenario("kp",false,true,9); Scenario("kp",true,true,9);
        Scenario("kp",false,true,2,2); Scenario("kp",false,true,9,9); Scenario("kp",true,true,9,9);
        Scenario("kp",false,true,2,2,conflictingReader:true);
        Scenario("kp",false,true,2,1); Scenario("kp",true,true,9,2); Scenario("kp",true,true,9,2,rejectPending:true);
    }

    private static SqlMaterialMarkupOriginal CompanySameOperand(SqlSectionIdentity owner,EstimateRow r,long procurement,double price)
    {
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        using var table=new System.Data.DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(double),typeof(string),typeof(string),typeof(string),typeof(double),typeof(string),
            typeof(long),typeof(double),typeof(long)];
        foreach(var type in types)table.Columns.Add("c"+table.Columns.Count,type);
        table.Rows.Add(owner.ProtocolEpoch,(long)r.SystemId,owner.ObjectId,r.Name,r.Unit,DBNull.Value,price,
            "KP","system",owner.Form,5d,DBNull.Value,procurement,DBNull.Value,(long)r.Id);
        using var reader=table.CreateDataReader();if(!reader.Read())throw new InvalidOperationException("Native operand missing");
        var identity=new SqlNoteWriteBaseline(reader,owner.ContractId,r.Id,schema32Fixture:true);
        return new(new SqlPurchasePriceOriginal(identity,V(price),V(null),SqlPositionNumericField.SalePrice),
            new SqlPurchasePriceOriginal(identity,V(5d),V(null),SqlPositionNumericField.PurchasePrice),procurement,V(null))
            {Quantity=V(2d),WorkCost=V(null),WorkSell=V(null)};
    }

    private static void CheckCompanySameReadback(ScopedEnterHarness h,EstimateRow[] roots,Func<int,long> procurement,
        List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> history)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        object? Member(object value,string name)=>value.GetType().GetProperty(name,flags)?.GetValue(value)??value.GetType().GetField(name,flags)?.GetValue(value);
        void Check(bool ok,string message){if(!ok)throw new InvalidOperationException("Company Same native "+message);}
        var tab=h.Get("_scopedSummaryFinancial")!;var parent=h.Get("_scopedEstimateFinancial")!;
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
        // Fresh synthetic terminal reader: exact known 11/12 prices, not
        // values reconstructed from displayed decimal or receipt payload.
        var actual=roots.ToDictionary(r=>(long)r.Id,r=>CompanySameOperand(displayed.Identity,r,procurement(r.Id),r.Id<=2?11d:12d));
        var identities=opening.Rows.ToDictionary(p=>p.Key,p=>p.Value with {});
        var expected=displayed.Graph.Cells.ToDictionary(p=>p.Key,p=>p.Value);
        foreach(var r in roots)expected[new(SqlWriteEntity.Position,r.Id,"price")]=SqlWriteValue.From(r.Id<=2?11d:12d);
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
        var stale=new Dictionary<long,SqlMaterialMarkupOriginal>(actual){[3]=CompanySameOperand(displayed.Identity,roots[2],procurement(3),10d)};
        var wrongProc=new Dictionary<long,SqlMaterialMarkupOriginal>(actual){[3]=CompanySameOperand(displayed.Identity,roots[2],procurement(1),12d)};
        Check(Read(stale,page) is null && Read(wrongProc,page) is null &&
            Read(actual,new SqlWriteFeedPage(cursor,events.Take(1).ToArray())) is null,"stale rate, overlapping procurement or incomplete feed admitted");
        var capture=typeof(EstimateView).GetMethod("CaptureCellReadback",flags)!.Invoke(h.Page,null);
        Check(capture is not null&&Member(capture,"GroupSource") is not null,"actual joint complete group receipt source missing");
        Check(typeof(EstimateView).GetMethod("CaptureAddressedGroupRead",flags)!.Invoke(h.Page,[capture,parent,h.Cursor]) is not null,
            "actual joint addressed reader could not capture both native roots");
        Console.WriteLine("PASS exact terminal native A/B parent and tab graphs, actual sparse capture, both receipts; stale rate/procurement/feed refused");
    }

    // Same native operand reader shape as SqlFinancialRootSeriesTests. Each
    // role owns its own immutable graph and independently decoded raw values.
    private static Dictionary<(long,string),SqlScopedNumericCell> InstallCompanySameFinancial(ScopedEnterHarness h,
        SqlSectionIdentity owner,EstimateRow[] roots,Func<int,long> procurement)
    {
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(bool estimate in new[]{true,false})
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
                P("name",r.Name);P("unit",r.Unit);P("price",10d);P("purchase_price",5d);P("qty",2d);
                P("formulas",null);P("work_price",null);P("work_cost",null);P("work_sell",null);
                if(!estimate)
                {
                    var scoped=operand.Sale.Identity.WithNumericOwner(owner);
                    numbers.Add((r.Id,"price"),new(scoped,SqlPositionNumericField.SalePrice,V(10d),V(null)){GroupMaterialPriceOnly=true});
                    numbers.Add((r.Id,"purchase_price"),new(scoped,SqlPositionNumericField.PurchasePrice,V(5d),V(null)){GroupMaterialPriceOnly=true});
                }
            }
            var original=new SqlFinancialGraphOriginal(h.Nonce,owner,new(owner.ContractId,graph))
                {EstimateCells=estimate,IndependentCompanyQuantities=new HashSet<long>()};
            var basis=Activator.CreateInstance(typeof(EstimateView).GetNestedType("ScopedFinancialBasis",BindingFlags.NonPublic)!,
                flags,null,[h.Cursor,original],null)!;
            basis=typeof(EstimateView).GetMethod("WithFinancialRootSeries",BindingFlags.Static|BindingFlags.NonPublic)!
                .Invoke(null,[basis,operands,CancellationToken.None,false])!;
            if(basis.GetType().GetProperty("FinancialRoots",flags)!.GetValue(basis) is not SqlFinancialGraphCommand.FinancialRootSeries series ||
                roots.Any(r=>!series.CanReserve(original,r.Id,"price")))
                throw new InvalidOperationException("Native company financial root capture refused fixture");
            h.Set(estimate?"_scopedEstimateFinancial":"_scopedSummaryFinancial",basis);
            if(!estimate)h.Set("_scopedSummaryPlans",series.Operands);
        }
        return numbers;
    }

    private static void Scenario(string mode,bool? reverseUnknown=null,bool fromEstimate=false,int count=2,int continueAt=0,bool rejectPending=false,bool conflictingReader=false,string? precise=null,bool sameRoot=false,bool quantityFirst=false,bool saleFirst=false,bool returnToKp=false,bool returnToSummary=false,bool returnBeforeLocal=false,bool thirdMaterials=false,bool thirdConflict=false,bool thirdInput=false,bool thirdPrepared=false,int thirdFault=0,bool discardDraft=false,string? workRead=null,bool thirdQty=false,bool fourthInput=false,bool failedDraft=false,bool draftUnknown=false,bool waitingText=false,string? returnedNext=null,bool sameGroupRead=false,bool sameGroupSuppliers=false,bool sameGroupMarkup=false,bool sameGroupCompany=false)
    {
        const int contract=41, obj=14, system=7;
        var n=Math.Max(4,count+2); var start=20m*n;
        var roots=Enumerable.Range(1,n).Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),"Узел "+id,"шт",2,10,20,5,false,""){ SystemId=system }).ToArray();
        if(sameGroupRead) for(int i=0;i<roots.Length;i++) roots[i]=roots[i] with {Name=i<2?"Group A":"Group B"};
        if(precise=="qty") { roots[0]=roots[0] with {Qty=2.675432m, Amount=26.75m}; start+=6.75m; }
        if(precise=="price") { roots[0]=roots[0] with {Price=2.675m, Amount=5.35m}; start-=14.65m; }
        var doc=new EstimateDocument(contract,"КП","КП","","","",0,false,false,"",1,n,roots,roots,
            new(contract,"kp","",0,start,0,start,start,0,n)){RoundRows=!sameGroupCompany,SmrMode="sum",Statistics=new(start,0,0)};
        if(reverseUnknown.HasValue || sameGroupRead)
        {
            var head=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,start,null,false,""){SystemId=system};
            doc=doc with { Rows=[head,..roots],NativeSectionOrders=new Dictionary<int,int?>{[system]=0},
                NativeSectionSources=new Dictionary<int,long?>{[system]=null},
                NativePositionOrders=roots.ToDictionary(r=>r.Id,r=>(system,(int?)null,(int?)(r.Id-1),(long?)null,(bool?)false)) };
        }
        using var h=new ScopedEnterHarness(doc,sameGroupCompany?new DocRow(contract,obj,"kp","KP",doc.Title,"","","",false,start,0,start,n)
            {CompanyId=2,LegalIdentity=new(null,false,"","",null,"")}:null);
        var host=(Border)h.Page.FindName("SummaryPanel");
        var panel=EstimateView.EnsureSummaryView(host,h.Page);
        h.Set("_estimate",null);
        // The offline harness binds its nonce after construction; install the
        // same real scoped visibility/visit observers as the ordinary owner.
        if(discardDraft || sameGroupRead)
            typeof(EstimateView).GetMethod("InitializeScopedEstimateFeed",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(h.Page,null);
        if(sameGroupRead)
        {
            ((System.Windows.Threading.DispatcherTimer)h.Get("_scopedEstimatePollTimer")!).Stop();
            h.Set("_scopedEstimatePollTimer",null);
        }
        if(reverseUnknown.HasValue || discardDraft || sameGroupRead) ((RadioButton)h.Page.FindName("SummaryModeTab")).IsChecked=true;
        else h.Page.RetentionCostMode("summary");
        if(discardDraft || sameGroupRead) h.WaitMountedCostGrid(panel.SummaryGrid);
        h.Set("_estimate",doc);
        var grid=panel.SummaryGrid;
        var records=roots.Select(row=>new CostSummaryRow(row.Id,system,row.Name,row.Unit,row.Qty,"",row.Qty*5,row.Amount,0,0,
            false,false,true,true,5,row.Price,null,null,false,5,false,false){ProcurementIdentityKnown=true}).ToArray();
        // Supplier-backed opening: the same native reader/finalizer creates
        // raw sale/plan/fact/supplier bits and distinct positive procurement IDs.
        long Procurement(int id)=>1000L+id;
        long Supplier(int id)=>(sameGroupCompany?id>=3:id==4)?202L:201L;
        string SupplierName(int id)=>Supplier(id)==202?"Supplier B":"Supplier A";
        if(sameGroupSuppliers) records=roots.Select(row=>SqlServerCostSummary.FinalizeRow(
            SqlServerCostSummary.MapNativeSummaryPosition(row.Id,system,row.Name,row.Unit,2d,10d,5d,null,null,null,
                SupplierName(row.Id),"","",true,Procurement(row.Id),true,Supplier(row.Id)),roundClientRows:!sameGroupCompany)
            .CaptureNativeComponents(NativeSummaryComponents.Empty)).ToArray();
        if(sameGroupMarkup) records=roots.Select(row=>SqlServerCostSummary.FinalizeRow(
            SqlServerCostSummary.MapNativeSummaryPosition(row.Id,system,row.Name,row.Unit,2d,10d,5d,10d,null,null,
                "","","",true,null),roundClientRows:true).CaptureNativeComponents(NativeSummaryComponents.Empty)).ToArray();
        var data=new CostSummaryData([(system,"Раздел",false)],records,[],[],0){RoundClientRows=!sameGroupCompany,DocumentTotals=reverseUnknown.HasValue || sameGroupRead ? doc.Totals : null};
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var r in roots)
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("purchase_price",5),("work_price",null),("area_manual",null)})
                numbers.Add((r.Id,f),ScopedEnterHarness.Number(h.Cursor,contract,obj,r,f,r.Id==1 && f==precise ? (f=="qty" ? 2.67543249d : 2.67500049d) : v,noCatalog:true));
        if(workRead is not null || sameGroupMarkup)
        {
            foreach(var r in roots)
            {
                var identity=numbers[(r.Id,"qty")].Identity;
                numbers.Add((r.Id,"work_cost"),new(identity,SqlPositionNumericField.WorkCost,SqlWriteValue.From(sameGroupMarkup?(double?)10d:null),SqlWriteValue.From(null)));
                numbers.Add((r.Id,"work_sell"),new(identity,SqlPositionNumericField.WorkSell,SqlWriteValue.From(null),SqlWriteValue.From(null)));
            }
        }
        var suppliers=roots.Take(sameGroupRead?n:n-1).ToDictionary(r=>(long)r.Id,r=>new SqlServerCostSummary.SummarySupplierWitness(
            0,null,"",null,system,obj,r.Name,r.Unit,"",null));
        if(sameGroupSuppliers)
        {
            suppliers=roots.ToDictionary(r=>(long)r.Id,r=>new SqlServerCostSummary.SummarySupplierWitness(
                Procurement(r.Id),Supplier(r.Id),"buy",SupplierName(r.Id),system,obj,r.Name,r.Unit,"",null){NativeInvoiceFact=null});
            // Supplier-backed positions have no independent plain editor. Only
            // retain the two group-only native operands supplied by that reader.
            numbers=numbers.Where(p=>p.Key.Item2 is "price" or "purchase_price").ToDictionary(p=>p.Key,p=>
                new SqlScopedNumericCell(p.Value.Identity,p.Value.Field,p.Value.Value,p.Value.FormulaEvidence){GroupMaterialPriceOnly=true});
            if(records.Any(r=>!suppliers[r.Id].MatchesPublishedRow(r)||
                !r.MatchesNativeNumber("price",numbers[(r.Id,"price")].Value)||
                !r.MatchesNativeNumber("purchase_price",numbers[(r.Id,"purchase_price")].Value)))
                throw new InvalidOperationException("Summary Same: supplier-backed native opening mismatch");
        }
        if(sameGroupMarkup && records.Any(r=>!r.ProcurementIdentityKnown || r.NativeProcurementId is not null ||
            !suppliers[r.Id].MatchesPublishedRow(r) || r.WCost!=20m || r.WSell!=0m || r.UWcost!=10m || r.UWsell is not null ||
            !r.MatchesNativeNumber("work_cost",numbers[(r.Id,"work_cost")].Value) || !r.MatchesNativeNumber("work_sell",numbers[(r.Id,"work_sell")].Value)))
            throw new InvalidOperationException("Summary Same: work-cost and native NULL sell opening mismatch");
        if(sameGroupCompany)
        {
            data=data with {Origin=new(contract,"qa","pilot","",true)};
            // Actual absent material tag and empty native tag table use the
            // default (no row rounding) rule, not a forged readback seal.
            h.Set("_scopedSummaryTotalsRules",new TagRules());
        }
        var owner=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"","kp",sameGroupCompany?2L:null,null,null,"",null,null,null,false,true);
        if(sameGroupCompany) numbers=InstallCompanySameFinancial(h,owner,roots,Procurement);
        var cellsFactory=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!
            .GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).Single(c=>c.GetParameters().Length==3);
        object BuildCells(Dictionary<(long,string),SqlScopedNumericCell> native)=>cellsFactory.Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),native,
            new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        var cells=BuildCells(numbers);
        h.Set("_scopedCells",sameGroupSuppliers?BuildCells(new()):cells);
        h.Set("_scopedSummaryNumbers",cells);
        if(sameGroupRead)
        {
            static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
            var identities=new SqlEstimateIdentityOriginal(h.Nonce,owner,roots.Select(r=>
                new SqlEstimateIdentityOriginal.Row(r.Id,system,null,null,false,V(r.Name),V(r.Unit),V(null),V(2d),V(null),V(null),V(null))))
                {EstimateCells=true};
            h.Set("_scopedEstimateIdentity",identities);h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
        }
        h.Set("_scopedSummarySuppliers",suppliers);h.Set("_summaryMode",mode);h.Set("_costSummaryData",data);
        foreach(var k in new[]{"_scopedSummaryOwner","_scopedSummaryCursor","_summaryFeedObserved","_summaryFeedBasis"})
            h.Set(k,h.Cursor);
        h.Set("_summaryFeedKinds",h.Get("_scopedFeedKinds"));h.Set("_summaryRevision",h.Get("_serverRevision"));
        typeof(EstimateView).GetMethod("SummaryRebuild",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,[false,null]);
        EstimateMaterialsPanel? third=null;
        if(thirdMaterials)
        {
            void Call(string method,params object?[] args)=>
                typeof(EstimateView).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,args);
            Call("EnsureMaterialsView");
            third=(EstimateMaterialsPanel)((Border)h.Page.FindName("MaterialsPanel")).Child;
            var positions=roots.Select(row=>new CostMaterialsPosition(row.Id,system,null,row.Name,row.Unit,row.Qty,row.Price,5,null,"","","",false)).ToArray();
            var materials=new CostMaterialsData([(system,"Раздел",false,null)],positions,0,null,false);
            h.Set("_scopedMaterialsCells",cells);
            h.Set("_materialsMode","kp"); h.Set("_materialsSort","kp"); h.Set("_materialsData",materials);
            foreach(var key in new[]{"_scopedMaterialsCursor","_materialsFeedObserved","_materialsFeedBasis"}) h.Set(key,h.Cursor);
            h.Set("_materialsFeedKinds",h.Get("_scopedFeedKinds")); h.Set("_materialsRevision",h.Get("_serverRevision"));
            Call("MaterialsPrepareCache"); Call("MaterialsRebuild",false,false);
        }
        h.Window.Activate();h.Window.UpdateLayout();
        Action? replacingPhysical=null;
        if(returnedNext is "stale" or "price-b-stale")
        {
            // Same real replacement window as SummaryGroupEditorOwnerChecks:
            // subscribe before WPF, so the collection has the new owner while
            // the older physical container is still ending its actual edit.
            var published=new ObservableCollection<EstimateView.SummaryRow>(grid.Items.OfType<EstimateView.SummaryRow>());
            published.CollectionChanged+=(_,args)=>
            {
                if(args.Action==NotifyCollectionChangedAction.Replace) replacingPhysical?.Invoke();
            };
            grid.ItemsSource=published;h.Window.UpdateLayout();
        }
        var source=grid.ItemsSource;
        var rows=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").OrderBy(r=>r.PositionId).ToArray();
        if(sameGroupRead)
        {
            void AssertGroup(bool condition,string message){if(!condition)throw new InvalidOperationException("Summary Same: "+message);}
            var groupA=rows.Single(r=>r.MemberIds.SequenceEqual([1L,2L]));
            var groupB=rows.Single(r=>r.MemberIds.SequenceEqual([3L,4L]));
            var groupTotal=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
            var groupPriceCol=grid.Columns.Single(c=>c.SortMemberPath==(sameGroupMarkup?"markup":"m_uprice"));
            if(sameGroupMarkup) groupPriceCol.Visibility=System.Windows.Visibility.Visible;
            TextBox? BeginGroup(EstimateView.SummaryRow row)=>ScopedEnterHarness.Begin(grid,row,groupPriceCol);
            void EditGroup(EstimateView.SummaryRow row,string text)
            {
                var box=BeginGroup(row)??throw new InvalidOperationException("Summary Same: genuine group editor refused");
                box.Text=text; ScopedEnterHarness.Enter(grid);
            }
            void ExactCommand(SqlWritePreparedCommand cmd,long[] ids,double after)
            {
                if(sameGroupMarkup)
                {
                    AssertGroup(cmd.Intent.AtomicGroupId is not null && cmd.Adapter is SqlPurchasePriceKeyCommand {HasMarkupCostDependency:true} markup &&
                        markup.MatchesOwnedGroupComposition(ids) && cmd.Intent.Changes.SequenceEqual(ids.Select(id=>new SqlWriteChange(
                            new(SqlWriteEntity.Position,id,"work_sell"),SqlWriteValue.From(null),SqlWriteValue.From(after)))) &&
                        cmd.Intent.Expectations.Where(e=>e.Target.Field=="work_cost").SequenceEqual(ids.Select(id=>new SqlWriteExpectation(
                            new(SqlWriteEntity.Position,id,"work_cost"),SqlWriteValue.From(10d)))),"exact work markup and cost dependencies differ");
                    return;
                }
                AssertGroup(cmd.Intent.AtomicGroupId is not null && cmd.Adapter is SqlPurchasePriceKeyCommand number &&
                    number.MatchesOwnedGroupComposition(ids) && cmd.Intent.Changes.Where(c=>c.Target.Field=="price").Select(c=>c.Target.Id).SequenceEqual(ids) &&
                    cmd.Intent.Changes.Where(c=>c.Target.Field=="price").All(c=>c.Expected.Value is double before && before==10d && c.Desired.Value is double value && value==after) &&
                    cmd.Intent.Changes.All(c=>ids.Contains(c.Target.Id) && (c.Target.Field=="price" || c.Target.Field=="formula_price" && c.Expected.Equals(c.Desired))),"native group ticket not exact");
            }
            bool GroupAmount(EstimateView.SummaryRow row,decimal expected)=>sameGroupMarkup?
                row.ShownMoney.Value.WSellText==(expected==0m?"":Money.Format(expected)):row.ShownMoney.Value.MSellText==Money.Format(expected);
            bool WorkFrame(decimal a,decimal b,int count)
            {
                if(!sameGroupMarkup)return true;
                if(groupA.ShownMoney.Value.WCostText!=Money.Format(40m)||groupB.ShownMoney.Value.WCostText!=Money.Format(40m)||
                    groupTotal.ShownMoney.Value.WCostText!=Money.Format(80m)||groupA.PreviewTotalSellText!=Money.Format(40m+a)||
                    groupB.PreviewTotalSellText!=Money.Format(40m+b)||groupTotal.PreviewTotalSellText!=Money.Format(80m+a+b)||
                    groupTotal.PreviewTotalCostText!=Money.Format(120m)||groupTotal.ShownMoney.Value.MSellText!=Money.Format(80m)||
                    a!=0m && SummaryMarkupInput.Parse(groupA.PreviewMarkupText)!=50m || b!=0m && SummaryMarkupInput.Parse(groupB.PreviewMarkupText)!=20m)return false;
                var tileNames=new[]{"SummaryTileMatValue","SummaryTileWorkValue","SummaryTileCostValue","SummaryTileSellValue","SummaryTileMatMarginValue","SummaryTileWorkMarginValue"};
                if(!tileNames.Select(n=>((TextBlock)panel.FindName(n)).Text).SequenceEqual(new[]{80m,a+b,120m,80m,40m,-80m}.Select(Money.Format)))return false;
                var drafts=(System.Collections.IDictionary)h.Get("_summaryMoneyDrafts")!;
                if(drafts.Count!=count)return false;
                foreach(var draft in drafts.Values.Cast<object>())
                {
                    if(draft.GetType().GetProperty("Rows",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(draft)
                        is not IReadOnlyDictionary<long,CostSummaryRow> projected || projected.Count!=2 || projected.Values.Any(r=>
                            r.Supplier!="" || r.NativeProcurementId is not null || !r.ProcurementIdentityKnown || r.Fact || r.FactPrice is not null ||
                            r.UWcost!=10m || r.WCost!=20m || r.UWsell!=(r.Id<=2?15m:12m) || r.WSell!=(r.Id<=2?30m:24m)))return false;
                }
                return true;
            }
            bool SupplierFrame(int count)
            {
                if(!sameGroupSuppliers)return true;
                if(groupA.SupplierMixed || groupA.SupplierRaw!="Supplier A" ||
                    (sameGroupCompany?groupB.SupplierMixed||groupB.SupplierRaw!="Supplier B":!groupB.SupplierMixed) || groupA.IsFact || groupB.IsFact ||
                    !ReferenceEquals(h.Get("_scopedSummarySuppliers"),suppliers))return false;
                var drafts=(System.Collections.IDictionary)h.Get("_summaryMoneyDrafts")!;
                if(drafts.Count!=count)return false;
                foreach(var draft in drafts.Values.Cast<object>())
                {
                    if(draft.GetType().GetProperty("Rows",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(draft)
                        is not IReadOnlyDictionary<long,CostSummaryRow> projected || projected.Count!=2)return false;
                    if(projected.Any(p=>p.Value.Supplier!=suppliers[p.Key].SupplierName || p.Value.NativeProcurementId!=suppliers[p.Key].ProcurementId ||
                        p.Value.Plan!=5m || p.Value.Fact || p.Value.FactPrice is not null || p.Value.MCost!=10m))return false;
                }
                return true;
            }
            var opening=sameGroupMarkup?0m:40m;var amountA=sameGroupMarkup?60m:44m;var amountB=48m;
            bool Frame(decimal a,decimal b,int count)=>GroupAmount(groupA,a)&&GroupAmount(groupB,b)&&GroupAmount(groupTotal,a+b)&&SupplierFrame(count)&&WorkFrame(a,b,count);
            AssertGroup(groupA.IsMerged&&groupB.IsMerged&&Frame(opening,opening,0),"exact mounted two-group native baseline absent");
            const BindingFlags privateFlags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            object? Member(object value,string name)=>value.GetType().GetProperty(name,privateFlags)?.GetValue(value)??value.GetType().GetField(name,privateFlags)?.GetValue(value);
            object? NativeSame(EstimateView.SummaryRow row)=>typeof(EstimateView).GetMethod("SummarySameRetainedNumericSource",privateFlags)!.Invoke(h.Page,[row,false,"price",null]);
            if(sameGroupCompany)
            {
                AssertGroup(NativeSame(groupA) is not null && NativeSame(groupB) is not null,"company retained native financial sources not proved by production selector");
                Console.WriteLine("PASS both company groups own exact independent parent/tab financial sources and distinct positive procurements");
            }
            EditGroup(groupA,sameGroupMarkup?"50":"11");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"Same A actual native group dispatched");
            ExactCommand(h.Submitted[0],[1L,2L],sameGroupMarkup?15d:11d);
            ScopedEnterHarness.Wait(()=>Frame(amountA,opening,1),"Same A canonical line and total before ACK");
            h.AckNext();var groupRead=h.HoldConfirmedReadback();
            var groupReceipts=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
            var groupKey=groupReceipts.Keys.Cast<object>().Single();var groupReceipt=groupReceipts[groupKey];
            if(sameGroupCompany)
            {
                var burst=h.Get("_scopedCellBurst")!;
                var lane=Member(burst,"SummaryGroupLane")!;
                var reservations=((System.Collections.IEnumerable)Member(lane,"Reservations")!).Cast<object>().ToArray();
                AssertGroup(ReferenceEquals(Member(lane,"CompanyBasis"),h.Get("_scopedSummaryFinancial")) &&
                    ReferenceEquals(Member(lane,"RetainedSameSuppliers"),suppliers) && reservations.Length==1 &&
                    Member(reservations[0],"SameNumericSource") is not null &&
                    Member(lane,"Owner") is Func<bool> own && own() &&
                    typeof(EstimateView).GetMethod("CompleteGroupWorkReceipts",privateFlags)!.Invoke(h.Page,[burst]) is true &&
                    !groupRead.IsCancellationRequested && NativeSame(groupB) is not null,
                    "own A group native receipt/read lease and independent B source not proved");
                Console.WriteLine("PASS actual company A committed exact group receipt and armed its reader; independent B still has complete native proof");
                AssertGroup(BeginGroup(groupA) is null&&!groupRead.IsCancellationRequested&&h.Submitted.Length==1,
                    "repeat retained A stole its reader");
                var staleMembership=groupB.MemberIds;
                groupB.MemberIds=[1L,4L];
                try{AssertGroup(BeginGroup(groupB) is null&&!groupRead.IsCancellationRequested&&h.Submitted.Length==1,"overlap stole reader");}
                finally{groupB.MemberIds=staleMembership;}
                h.Set("_scopedSummarySuppliers",new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(suppliers));
                try{AssertGroup(BeginGroup(groupB) is null&&!groupRead.IsCancellationRequested&&h.Submitted.Length==1,"detached supplier source stole reader");}
                finally{h.Set("_scopedSummarySuppliers",suppliers);}
                AssertGroup(NativeSame(groupB) is not null,"negative controls did not restore exact native source");
            }
            groupReceipts.Remove(groupKey);
            try{AssertGroup(BeginGroup(groupB) is null&&!groupRead.IsCancellationRequested&&h.Submitted.Length==1,"missing A receipt stole reader");}
            finally{groupReceipts.Add(groupKey,groupReceipt);}
            if(sameGroupCompany)
            {
                var next=BeginGroup(groupB);
                if(next is null) AssertGroup(!groupRead.IsCancellationRequested&&h.Submitted.Length==1,
                    "refused B unexpectedly stole A own reader");
                AssertGroup(next is not null,"RED legitimate independent company supplier B group refused after A own ACK/read");
                next!.Text="12";ScopedEnterHarness.Enter(grid);
            }
            else EditGroup(groupB,sameGroupMarkup?"20":"12");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"Same B independent native group dispatched");
            ExactCommand(h.Submitted[1],[3L,4L],12d);
            AssertGroup(groupRead.IsCancellationRequested&&ReferenceEquals(source,grid.ItemsSource)&&h.Submitted[0].Intent.OperationId!=h.Submitted[1].Intent.OperationId&&
                !h.Submitted[0].DomainScope.ConflictsWith(h.Submitted[1].DomainScope),"independent group handoff did not retain original frame");
            ScopedEnterHarness.Wait(()=>Frame(amountA,amountB,2),"Same A+B canonical group and total before B ACK");
            h.FinishObsoleteRead(groupRead);h.FinishCrossTab(2,false,false);
            var groupHistory=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
            var firstGroup=(SqlPurchasePriceKeyCommand)groupHistory[0].Command.Adapter;
            AssertGroup(firstGroup.CreateInverse(h.Session,groupHistory[0].Result,Guid.NewGuid()).Intent.Changes.SequenceEqual(
                groupHistory[0].Result.Receipt!.Changes.Select(c=>new SqlWriteChange(c.Target,c.After,c.Before))),"A own Undo must restore all native members");
            if(sameGroupCompany)CheckCompanySameReadback(h,roots,Procurement,groupHistory);
            var finalGroupReader=h.HoldConfirmedReadback();
            if(sameGroupCompany)
            {
                AssertGroup(BeginGroup(groupA) is null&&!finalGroupReader.IsCancellationRequested&&h.Submitted.Length==2,
                    "third/repeat group stole two-receipt reader");
            }
            Console.WriteLine("PASS Summary Same group A own ACK/read → disjoint group B: exact groups, totals, both native receipts/Undo; missing receipt refused");
            if(sameGroupSuppliers) Console.WriteLine("PASS native retained supplier IDs, distinct procurement IDs, mixed supplier membership, unchanged plan/fact and exact price-only group changes");
            if(sameGroupMarkup) Console.WriteLine("PASS Same work markup 50%/20%: raw work_cost10 unchanged, NULL work_sell -> 15/12, group work sell60/48 and sum108 before ACK, own Undo to NULL");
            return;
        }
        if(waitingText) { h.CheckWaitingInput(grid,rows[1],grid.Columns.Single(c=>c.SortMemberPath=="m_uprice")); return; }
        var group=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader);
        TextBox? Begin(EstimateView.SummaryRow r,string field)=>
            ScopedEnterHarness.Begin(grid,r,grid.Columns.Single(c=>c.SortMemberPath==field));
        void Edit(int i,string field,string text)
        {
            var editor=Begin(rows[i],field)??throw new InvalidOperationException($"Summary {mode}: missing {i}:{field} editor");
            editor.Text=text; ScopedEnterHarness.Enter(grid);
        }
        void Check(bool ok,string detail) { if(!ok) throw new InvalidOperationException($"Summary {mode}: {detail}"); }
        if(workRead is not null)
        {
            var sale=workRead=="m_uprice";
            var first=sale?"w_usell":"w_ucost";
            var firstField=sale?"work_sell":"work_cost";
            var nextField=sale?"price":"work_sell";
            foreach(var c in grid.Columns.Where(c=>c.SortMemberPath==first || c.SortMemberPath==workRead)) c.Visibility=System.Windows.Visibility.Visible;
            Edit(0,first,"7"); ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"first actual work price");
            ScopedEnterHarness.Wait(()=>(sale?group.ShownMoney.Value.WSellText:group.ShownMoney.Value.WCostText)==Money.Format(14),
                "first canonical group before its ACK");
            h.AckNext();
            var reader=h.HoldConfirmedReadback();
            Check(Begin(rows[0],first) is null && !reader.IsCancellationRequested,"same work key stole own reader");
            var epoch=h.Get("_scopedCellReadbackEpoch"); h.Set("_scopedCellReadbackEpoch",Guid.NewGuid());
            try { Check(Begin(rows[0],workRead) is null && !reader.IsCancellationRequested,"replaced receipt owner admitted mixed editing"); }
            finally {h.Set("_scopedCellReadbackEpoch",epoch);}
            Edit(0,workRead,"12");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"mixed confirmed work prefix admitted independent field");
            Check(reader.IsCancellationRequested && ReferenceEquals(source,grid.ItemsSource),"mixed read handoff replaced mounted owner");
            ScopedEnterHarness.Wait(()=> (sale?rows[0].ShownMoney.Value.WSellText:rows[0].ShownMoney.Value.WCostText)==Money.Format(14) &&
                (sale?rows[0].ShownMoney.Value.MSellText:rows[0].ShownMoney.Value.WSellText)==Money.Format(24) &&
                (sale?group.ShownMoney.Value.MSellText:group.ShownMoney.Value.WSellText)==Money.Format(sale?start+4:24),
                "new line and group lost confirmed work money");
            // SqlWriteIntent sorts physical targets: sale also retains its exact
            // formula_price key (even null -> null) before the price key.
            SqlWriteChange Change(string field,double? before,double? after) =>
                new(new(SqlWriteEntity.Position,rows[0].PositionId,field),SqlWriteValue.From(before),SqlWriteValue.From(after));
            SqlWriteChange[] expectedFirst=[Change(firstField,null,7)];
            SqlWriteChange[] expectedNext=sale?[Change("formula_price",null,null),Change("price",10,12)]:[Change(nextField,null,12)];
            Check(h.Submitted[0].Intent.Changes.SequenceEqual(expectedFirst) && h.Submitted[1].Intent.Changes.SequenceEqual(expectedNext) &&
                h.Submitted[0].Intent.OperationId!=h.Submitted[1].Intent.OperationId,
                "expected individual native cells (including exact formula key) and operations");
            h.FinishObsoleteRead(reader); h.FinishCrossTab(2,false,false);
            Console.WriteLine($"PASS Summary confirmed {firstField} -> {nextField} same position: actual routed editors, exact joint money, own FIFO/readback/Undo");
            return;
        }
        if(precise is not null)
        {
            h.CheckCostLiteral(grid, rows[0], grid.Columns.Single(c=>c.SortMemberPath==(precise=="qty" ? "qty" : "m_uprice")),
                "_scopedSummaryCursor", precise, precise=="qty" ? rows[0].QtyRaw : rows[0].PriceUnitRaw, 2.675d);
            return;
        }
        if(failedDraft)
        {
            h.Window.Activate();Edit(0,"qty","3");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"Summary first native quantity held");
            var draft=Begin(rows[1],"m_uprice")??throw new Exception("Independent Summary draft unavailable");
            draft.Text="23,456";
            h.FailWithUnsubmittedCostDraft(grid,rows[1].PositionId,"price",draft.Text,draftUnknown);
            Check(panel.SummaryTileSellValue.Text==Money.Format(start),"failed first write must not retain predicted Summary totals");
            return;
        }
        if(discardDraft)
        {
            if(returnedNext is not null)
            {
                // The ordinary published view already prepares this shared
                // position index. The synthetic mount skips its real opener.
                var prepared=(EstimateRowViewIndex)typeof(EstimateView).GetProperty("RowViewIndex",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(h.Page)!;
                _=prepared.ByPositionId;
            }
                        var firstPrice=returnedNext is "price" or "price-stale" or "price-escape" or "price-unknown" or "price-b-stale" or "price-same" or
                "price-qty-next" or "price-qty-escape" or "price-qty-unknown";
            var nextQuantity=returnedNext is "qty-next" or "price-qty-next" or "price-qty-escape" or "price-qty-unknown";
            var nextField=nextQuantity?"qty":"m_uprice";
            var nextInput=nextQuantity?"4":"12";
            decimal amountA=firstPrice?22m:30m;
            Edit(0,firstPrice?"m_uprice":"qty",firstPrice?"11":"3");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && (!firstPrice || rows[0].ShownMoney.Value.MSellText==Money.Format(amountA)),
                "Summary first accepted and painted before tab draft");
            var draft=Begin(rows[1],"m_uprice")??throw new Exception("No independent Summary draft");
            draft.Text="незавершённое";
            h.DiscardGridDraftAndSwitch(grid,"EstimateModeTab","estimate",()=>rows[0].ShownMoney.Value.MSellText==Money.Format(amountA),preview:true);
            if(returnedNext is not null)
            {
                // This is the actual held OWN native reader after a real radio
                // switch and return; its original editor owner stays retired.
                var reader=(System.Threading.CancellationTokenSource)h.Get("_reloadCancellation")!;
                var lease=h.Get("_inputReadback"); var burst=h.Get("_scopedCellBurst")!;
                const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
                Func<bool> Owner(string key)=>(Func<bool>)burst.GetType().GetProperty(key,members)!.GetValue(burst)!;
                var oldWriter=Owner("CostTabOwner"); var oldReader=Owner("CostTabReadOwner");
                var held=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)h.Get("_scopedCellReadbacks")!;
                if(firstPrice)
                {
                    var firstReceipt=held.Single().Value.Receipt;
                    var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
                    Check(!oldWriter() && oldReader() && firstReceipt.ClientSessionId==h.Session &&
                        firstReceipt.OperationId==h.Submitted[0].Intent.OperationId && history.Count==1 &&
                        ReferenceEquals(history[0].Result.Receipt,firstReceipt),"retired price writer or wrong own A receipt/Undo");
                    var inverse=((SqlPurchasePriceKeyCommand)history[0].Command.Adapter).CreateInverse(h.Session,history[0].Result,Guid.NewGuid());
                    Check(inverse.Intent.Changes.SequenceEqual(firstReceipt.Changes.Select(d=>new SqlWriteChange(d.Target,d.After,d.Before))),
                        "price A native inverse differs from its own receipt");
                    if(returnedNext=="price-stale")
                    {
                        var physical=rows[0];var paint=physical.DisplayedPrice(true)??throw new InvalidOperationException("No original sale paint");
                        Check(physical.OwnsSalePaint(paint,true),"A's original price paint was not settled");
                        var finish=physical.BeginSalePricePreview(paint.Text,"m_uprice");
                        finish(PendingCellOutcome.Confirmed);
                        Check(physical.DisplayedPrice(true) is {} replaced && !ReferenceEquals(replaced,paint) && replaced.Text==paint.Text &&
                            physical.OwnsSalePaint(replaced,true) && !oldReader() && !oldWriter() && h.Submitted.Length==1 &&
                            ReferenceEquals(firstReceipt,held.Single().Value.Receipt) && h.Get("_saveAwaitingReadback") is true,
                            "a value-equal replacement sale token acquired A's retained read authority");
                        Console.WriteLine("PASS returned Summary refuses stale settled price token with identical value, retains A receipt/Undo");
                        return;
                    }
                }
                var own=held.Single();
                Check(!oldWriter() && oldReader() && own.Value.Receipt.OperationId==h.Submitted[0].Intent.OperationId &&
                    ReferenceEquals(grid.ItemsSource,source),"expected exact returned own readback, not a revived editor");
                // Each rejection runs on its own fresh state: a true peer or
                // conflict is allowed to retire the previous display forever.
                if(returnedNext is "same" or "price-same" or "peer" or "visit" or "filter" or "conflict" or "receipt")
                {
                    switch(returnedNext)
                    {
                        case "peer": h.Set("_summaryFeedObserved",new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version+1,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId));break;
                        case "visit": h.Set("_summaryFeedVisit",(int)h.Get("_summaryFeedVisit")!+1);break;
                        case "filter": h.Set("_summaryTransportFilterVersion",(long)h.Get("_summaryTransportFilterVersion")!+1);break;
                        case "conflict": h.Set("_serverConflict",true);break;
                        case "receipt": held.Remove(own.Key);break;
                    }
                    try
                    {
                        Check(Begin(rows[returnedNext is "same" or "price-same"?0:1],"m_uprice") is null &&
                            ReferenceEquals(oldWriter,Owner("CostTabOwner")) && ReferenceEquals(oldReader,Owner("CostTabReadOwner")) &&
                            !oldWriter() && h.Submitted.Length==1,"returned reader accepted "+returnedNext);
                        if(returnedNext is "same" or "price-same")Check(!reader.IsCancellationRequested && ReferenceEquals(lease,h.Get("_inputReadback")),"overlap stole exact A reader");
                    }
                    finally{if(returnedNext=="receipt")held.Add(own.Key,own.Value);}
                    Console.WriteLine("PASS returned Summary refuses "+returnedNext+" without B or rebind");
                    return;
                }
                var next=Begin(rows[1],nextField)??throw new InvalidOperationException("RED: independent Summary "+nextField+" B waits for returned "+(firstPrice?"price":"qty")+" A's exact own reader");
                Check(reader.IsCancellationRequested && ReferenceEquals(burst,h.Get("_scopedCellBurst")) &&
                    !oldWriter() && Owner("CostTabOwner")() && h.Submitted.Length==1,"B did not safely take the same queue and retire only A's reader");
                if(returnedNext is "stale" or "price-b-stale")
                {
                    var published=(ObservableCollection<EstimateView.SummaryRow>)source;
                    var physical=rows[1];var replacement=physical with {};
                    Check(replacement.Equals(physical) && !ReferenceEquals(replacement,physical),"expected value-equal replacement");
                    var slot=published.IndexOf(physical);bool notified=false;
                    next.Text="12";
                    replacingPhysical=()=>
                    {
                        notified=true;
                        Check(ReferenceEquals(grid.CurrentCell.Item,physical) && ReferenceEquals(published[slot],replacement) &&
                            ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),next),
                            "old actual B editor must still be mounted after native source replaced");
                        ScopedEnterHarness.Enter(grid);
                        Check(h.Submitted.Length==1 && !Owner("CostTabOwner")(),"stale B borrowed replacement authority");
                    };
                    published[slot]=replacement;replacingPhysical=null;
                    ((EstimateRefreshScheduler)h.Get("_reloadTimer")!).Stop();
                    h.FinishObsoleteRead(reader);
                    var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
                    Check(notified && h.Submitted.Length==1 && held.Count==1 && ReferenceEquals(held.Single().Value.Receipt,own.Value.Receipt) &&
                        history.Count==1 && ReferenceEquals(history[0].Result.Receipt,own.Value.Receipt) && h.Get("_saveAwaitingReadback") is true &&
                        !oldWriter() && !Owner("CostTabReadOwner")(),"stale B lost A receipt/Undo or reused obsolete reader");
                    Console.WriteLine("PASS actual stale value-equal B refuses Enter, retains A receipt/Undo and requires reconciliation");
                    return;
                }
                if(returnedNext is "escape" or "price-escape" or "price-qty-escape")
                {
                    next.Text=nextInput;
                    Check(grid.CancelEdit(DataGridEditingUnit.Cell) && grid.CancelEdit(DataGridEditingUnit.Row) &&
                        !GridEditInteraction.HasLayoutBlockingEdit(grid),"Escape left a live or blocked native editor");
                    // The fixture pauses the actual reader before opening its
                    // nonexistent pipe. Consume the queued retry before
                    // pumping the old cancellation, just as HoldConfirmedReadback
                    // does at an ACK boundary; no production fence is changed.
                    ((EstimateRefreshScheduler)h.Get("_reloadTimer")!).Stop();
                    h.FinishObsoleteRead(reader);
                    Check(h.Submitted.Length==1 && held.Count==1 && ReferenceEquals(own.Value.Receipt,held.Single().Value.Receipt) &&
                        Owner("CostTabReadOwner")(),"Escape submitted B or lost A");
                    var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
                    Check(history.Count==1 && ReferenceEquals(history[0].Command,h.Submitted[0]) &&
                        ReferenceEquals(history[0].Result.Receipt,own.Value.Receipt),"Escape lost the exact A own Undo history");
                    var inverse=((SqlPurchasePriceKeyCommand)history[0].Command.Adapter).CreateInverse(h.Session,history[0].Result,Guid.NewGuid());
                    Check(inverse.Intent.Changes.SequenceEqual(own.Value.Receipt.Changes.Select(d=>new SqlWriteChange(d.Target,d.After,d.Before))),
                        "A's Undo after Escape must restore only its own native before-image");
                    _=h.HoldConfirmedReadback(); // still able to reconcile A alone
                    Console.WriteLine("PASS escaped B leaves exact A receipt, native Undo and terminal reader");
                    return;
                }
                next.Text=nextInput;ScopedEnterHarness.Enter(grid);
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"distinct B on same returned queue");
                Check(h.Submitted[1].Intent.ClientSessionId==h.Session && h.Submitted[1].Intent.Changes.Any(d=>
                    d.Target.Id==rows[1].PositionId && d.Target.Field==(nextQuantity?"qty":"price") &&
                    d.Expected.Value is double prior && prior==(nextQuantity?2d:10d) && d.Desired.Value is double desired && desired==(nextQuantity?4d:12d)),
                    "wrong native B original");
                Check(rows[0].ShownMoney.Value.MSellText==Money.Format(amountA) && rows[1].ShownMoney.Value.MSellText==Money.Format(nextQuantity?40:24),
                    "accepted numbers lost their own display");
                h.FinishObsoleteRead(reader);
                var returnUnknown=returnedNext is "unknown" or "price-unknown" or "price-qty-unknown";
                h.FinishCrossTab(2,returnUnknown,false);
                if(!returnUnknown)
                {
                    // FinishCrossTab checked both actual receipts and own Undo.
                    // Require the final native reader to remain current too.
                    Check(held.Count==2 && !oldWriter(),"A+B receipt ledger or old owner changed");
                    _=h.HoldConfirmedReadback();
                    Console.WriteLine("PASS returned Summary "+(firstPrice?"price":"qty")+" A -> independent "+nextField+" B, both actual own receipts, terminal reader and Undo");
                }
            }
            return;
        }
        if(reverseUnknown is bool unknown)
        {
            var identity=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
            static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
            h.Set("_scopedEstimateIdentity",new SqlEstimateIdentityOriginal(h.Nonce,identity,roots.Select(r=>
                new SqlEstimateIdentityOriginal.Row(r.Id,system,null,null,false,V(r.Name),V(r.Unit),V(null),V(2d),V(null),V(null),V(null))))
                {EstimateCells=true});
            h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",identity);
            var index=(EstimateRowViewIndex)typeof(EstimateView).GetProperty("RowViewIndex",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(h.Page)!;
            _=index.ByPositionId;
            var a=index.MountedPosition(roots[0].Id)!; var b=index.MountedPosition(roots[1].Id)!;
            var kp=(DataGrid)h.Page.FindName("EstimateGrid"); var qty=kp.Columns.Single(c=>c.SortMemberPath=="qty");
            var thirdSource=third?.MaterialsGrid.ItemsSource;
            void OpenThird(bool afterAck=false)
            {
                if(third is null) return;
                var thirdRow=third.MaterialsGrid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>!r.IsSystemHeader && r.PositionId==a.Id);
                bool Initial()=>thirdRow.PendingAmountText==Money.Format(20) && third.MatTileRevValue.Text==Money.Format(start);
                if(!afterAck)
                {
                    if(thirdConflict) h.Set("_materialsFeedObserved",null);
                    var radio=(RadioButton)h.Page.FindName("MaterialsModeTab");
                    if(returnBeforeLocal) h.ReturnBeforeLocal(radio,(Border)h.Page.FindName("MaterialsPanel"),Initial,estimateWorker:!fromEstimate);
                    else radio.IsChecked=true;
                    Check(third.IsVisible,"third warm Materials was pinned by SQL");
                    if(thirdConflict) h.Set("_materialsFeedObserved",h.Cursor);
                }
                if(thirdConflict) Check(Initial(),"a revoked Materials checkpoint acquired borrowed money");
                else ScopedEnterHarness.Wait(()=>thirdRow.PreviewQtyText==NumberText.QtyText(3) &&
                    thirdRow.PendingSaleText==Money.Format(12) && thirdRow.PendingAmountText==Money.Format(36) &&
                    thirdRow.PendingPurchaseAmount==Money.Format(15) && third.MatTileRevValue.Text==Money.Format(start+16) &&
                    third.MatContractPreview.Visibility==System.Windows.Visibility.Visible &&
                    third.MatContractPreview.Text.Contains(Money.Format(start+16)),
                    "third warm Materials displays the same admitted pair before SQL");
                Check(h.Submitted.Length==(afterAck?2:1) && ReferenceEquals(thirdSource,third.MaterialsGrid.ItemsSource) &&
                    thirdRow.Source is {Qty:2,Price:10} &&
                    ScopedEnterHarness.Begin(third.MaterialsGrid,thirdRow,third.MaterialsGrid.Columns.Single(c=>Equals(c.Header,"Цена клиенту"))) is null,
                    "third Materials replaced its native originals, acquired a writer or awaited SQL");
            }
            void ReturnToEstimate(bool afterAck=false)
            {
                if(!returnToKp) return;
                if(!afterAck) ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                var footer=(TextBlock)h.Page.FindName("MaterialsText");
                var section=kp.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem);
                ScopedEnterHarness.Wait(()=>a.DisplayAmount==36 && a.PreviewQtyText==EstimateVisualPolicy.Quantity(3) &&
                    a.PreviewPriceText==EstimateVisualPolicy.Money(12) && footer.Text==EstimateVisualPolicy.AmountText(start+16) &&
                    section.OwnsSectionAmountPreview(start+16),"return КП retains same-root row, section and contract");
                Check(h.Submitted.Length==(afterAck?2:1),"third navigation sent a writer or awaited SQL");
                Check(a.Source.Qty==2 && a.Source.Price==10 && ScopedEnterHarness.Begin(kp,a,qty) is null,
                    "display return did not preserve original owner or admitted another editor");
            }
            bool ExtraRoot()
            {
                if(!thirdInput) return false;
                if(thirdPrepared) ScopedEnterHarness.Wait(()=>panel.SummaryTileSellValue.Text==Money.Format(start+16),
                    "pair prepared without SQL ACK");
                Check(Begin(rows[0],"m_uprice") is null,"same native sale key admitted as independent tail");
                h.Set("_summaryFeedObserved",null);
                Check(Begin(rows[1],"m_uprice") is null,"foreign feed acquired tail");
                h.Set("_summaryFeedObserved",h.Cursor);
                Edit(1,thirdQty?"qty":"m_uprice",thirdQty?"3":"15");
                Check(h.Submitted.Length==1 && rows[0].ShownMoney.Value.MSellText==Money.Format(36) &&
                    rows[1].ShownMoney.Value.MSellText==Money.Format(30),"independent third native sale waited for preceding receipt");
                ScopedEnterHarness.Wait(()=>group.ShownMoney.Value.MSellText==Money.Format(start+26) &&
                    panel.SummaryTileSellValue.Text==Money.Format(start+26) &&
                    panel.SummaryTileSellDetail.Text.Contains(Money.Format(start+26)),"same-root pair plus independent tail uses cumulative contract");
                if(fourthInput)
                {
                    Check(Begin(rows[1],"qty") is null,"tail repeat cannot borrow its old native original");
                    Edit(2,"m_uprice","13");
                    ScopedEnterHarness.Wait(()=>rows[2].ShownMoney.Value.MSellText==Money.Format(26) &&
                        group.ShownMoney.Value.MSellText==Money.Format(start+32) && panel.SummaryTileSellValue.Text==Money.Format(start+32),
                        "fourth independent sale and third quantity retain canonical total while first SQL is held");
                    Check(h.Submitted.Length==1,"fourth writer dispatched before own preceding ACKs");
                }
                if(thirdFault==1) {h.FinishCrossTab(1,true,false);return true;}
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered opposing receipt");
                if(thirdFault==2) {h.FinishCrossTab(2,true,true);return true;}
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==3,"disjoint third sale after both actual ACKs");
                Check(h.Submitted[2].Intent.Changes.Any(d=>d.Target.Id==rows[1].PositionId && d.Target.Field==(thirdQty?"qty":"price") &&
                    Equals(d.Expected.Value,thirdQty?2d:10d) && Equals(d.Desired.Value,thirdQty?3d:15d)),"tail used the pair's native original");
                if(fourthInput)
                {
                    h.AckNext();ScopedEnterHarness.Wait(()=>h.Submitted.Length==4,"fourth actual SQL writer after third receipt");
                    Check(h.Submitted[3].Intent.Changes.Any(d=>d.Target.Id==rows[2].PositionId && d.Target.Field=="price" &&
                        d.Expected.Value is 10d && d.Desired.Value is 13d),"fourth writer's original");
                }
                h.FinishCrossTab(fourthInput?4:3,false,false);
                h.CheckOpposingPairTailReadback();
                return true;
            }
            if(fromEstimate)
            {
                h.Set("_estimate",null); ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true; h.Set("_estimate",doc);
                if(saleFirst)
                {
                    var saleColumn=kp.Columns.Single(c=>c.SortMemberPath=="price");
                    var saleEditor=ScopedEnterHarness.Begin(kp,a,saleColumn)??throw new InvalidOperationException("КП price A unavailable");
                    saleEditor.Text="12"; ScopedEnterHarness.Enter(kp);
                    ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && a.DisplayAmount==24 &&
                        ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(start+4),"held КП price row and contract");
                    ((RadioButton)h.Page.FindName("SummaryModeTab")).IsChecked=true;
                    ScopedEnterHarness.Wait(()=>rows[0].PreviewSalePriceText==Money.Format(12) &&
                        rows[0].ShownMoney.Value.MSellText==Money.Format(24) && panel.SummaryTileSellValue.Text==Money.Format(start+4),
                        "borrowed price on warm Summary before receipt");
                    Check(Begin(rows[1],"qty") is null,"price prefix cannot authorize another root");
                    var observed=h.Get("_summaryFeedObserved"); h.Set("_summaryFeedObserved",null);
                    Check(Begin(rows[0],"qty") is null,"foreign feed acquired the price prefix");
                    h.Set("_summaryFeedObserved",observed);
                    Edit(0,"qty","3");
                    Check(h.Submitted.Length==1 && ReferenceEquals(grid.ItemsSource,source) &&
                        rows[0].PreviewQtyText==NumberText.QtyText(3) && rows[0].PreviewSalePriceText==Money.Format(12) &&
                        rows[0].ShownMoney.Value.MSellText==Money.Format(36),"same root price and quantity must paint before first ACK");
                    if(ExtraRoot()) return;
                    if(returnBeforeLocal && !thirdMaterials)
                        h.ReturnBeforeLocal((RadioButton)h.Page.FindName("EstimateModeTab"),(Border)h.Page.FindName("EstimateTablePanel"),
                            ()=>a.DisplayAmount==24 && ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(start+4),
                            estimateWorker:false);
                    else if(!returnBeforeLocal) ScopedEnterHarness.Wait(()=>group.ShownMoney.Value.MSellText==Money.Format(start+16) &&
                        panel.SummaryTileSellValue.Text==Money.Format(start+16),"same root section and contract before price ACK");
                    OpenThird();
                    ReturnToEstimate();
                    h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered Summary quantity after КП sale");
                    OpenThird(afterAck:true);
                    ReturnToEstimate(afterAck:true);
                    Check(h.Submitted[1].Intent.ClientSessionId==h.Session && h.Submitted[1].Intent.Changes.Any(d=>
                        d.Target.Id==rows[0].PositionId && d.Target.Field=="qty" && d.Expected.Value is 2d && d.Desired.Value is 3d),
                        "same root quantity must use untouched native original");
                    h.FinishCrossTab(2,unknown,false);
                    Console.WriteLine($"PASS warm КП sale → Summary same-root qty, own ACK and joint amount before SQL; unknown={unknown}");
                    return;
                }
                var qtyEdit=ScopedEnterHarness.Begin(kp,a,qty)??throw new InvalidOperationException("КП qty A unavailable");
                qtyEdit.Text="3"; ScopedEnterHarness.Enter(kp);
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && a.DisplayAmount==30 &&
                    ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(start+10),"КП A row and contract");
                ((RadioButton)h.Page.FindName("SummaryModeTab")).IsChecked=true;
                ScopedEnterHarness.Wait(()=>rows[0].PreviewQtyText==NumberText.QtyText(3) && panel.SummaryTileSellValue.Text==Money.Format(start+10),
                    "A on warm Summary before receipt");
                Check(Begin(rows[1],"qty") is null && Begin(rows[^1],"m_uprice") is null,
                    "unsupported field or missing peer opened");
                if(sameRoot)
                {
                    h.Set("_serverConflict",true);
                    Check(Begin(rows[0],"m_uprice") is null,"conflict acquired projected quantity");
                    h.Set("_serverConflict",false); h.Set("_summaryFeedObserved",null);
                    Check(Begin(rows[0],"m_uprice") is null,"foreign feed acquired projected quantity");
                    h.Set("_summaryFeedObserved",h.Cursor);
                    Edit(0,"m_uprice","12");
                    Check(h.Submitted.Length==1 && ReferenceEquals(grid.ItemsSource,source) &&
                        rows[0].PreviewQtyText==NumberText.QtyText(3) && rows[0].ShownMoney.Value.MSellText==Money.Format(36),
                        "same root quantity and sale did not paint before first ACK");
                    if(ExtraRoot()) return;
                    if(returnBeforeLocal && !thirdMaterials)
                        h.ReturnBeforeLocal((RadioButton)h.Page.FindName("EstimateModeTab"),(Border)h.Page.FindName("EstimateTablePanel"),
                            ()=>a.DisplayAmount==30 && ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(start+10),
                            estimateWorker:false);
                    else if(!returnBeforeLocal) ScopedEnterHarness.Wait(()=>group.ShownMoney.Value.MSellText==Money.Format(start+16) &&
                        panel.SummaryTileSellValue.Text==Money.Format(start+16),"same root section and contract before quantity ACK");
                    OpenThird();
                    ReturnToEstimate();
                    h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered same-root price after quantity");
                    OpenThird(afterAck:true);
                    ReturnToEstimate(afterAck:true);
                    Check(h.Submitted[1].Intent.ClientSessionId==h.Session && h.Submitted[1].Intent.Changes.Any(d=>
                        d.Target.Id==rows[0].PositionId && d.Target.Field=="price" && d.Expected.Value is 10d && d.Desired.Value is 12d),
                        "same-root price must use its untouched native original");
                    h.FinishCrossTab(2,unknown,false);
                    Console.WriteLine($"PASS warm КП qty → Summary same-root sale, joint row/section/contract and exact ACK/Undo; unknown={unknown}");
                    return;
                }
                h.Set("_serverConflict",true); Check(Begin(rows[1],"m_uprice") is null,"conflict acquired projected A"); h.Set("_serverConflict",false);
                h.Set("_summaryFeedObserved",null); Check(Begin(rows[1],"m_uprice") is null,"missing destination checkpoint"); h.Set("_summaryFeedObserved",h.Cursor);
                Edit(1,"m_uprice","12");
                Check(h.Submitted.Length==1 && ReferenceEquals(grid.ItemsSource,source) && rows[0].PreviewQtyText==NumberText.QtyText(3) &&
                    rows[0].ShownMoney.Value.MSellText==Money.Format(30) && rows[1].ShownMoney.Value.MSellText==Money.Format(24),
                    "real Summary B or retained A did not paint before ACK");
                ScopedEnterHarness.Wait(()=>group.ShownMoney.Value.MSellText==Money.Format(start+14) && panel.SummaryTileSellValue.Text==Money.Format(start+14) &&
                    panel.SummaryTileSellDetail.Text.Contains(Money.Format(start+14)),"A+B Summary group/contract before SQL ACK");
                var expectedTotal=start+14;
                for(var i=2;i<count;i++)
                {
                    if(i==count-1)
                    {
                        var drafts=(System.Collections.IDictionary)h.Get("_summaryMoneyDrafts")!;
                        var keys=drafts.Keys.Cast<object>().ToArray(); var old=drafts[keys[1]];
                        drafts[keys[1]]=drafts[keys[2]];
                        try { Check(Begin(rows[i],"m_uprice") is null,"substituted middle native draft admitted the tail"); }
                        finally { drafts[keys[1]]=old; }
                        Check(Begin(rows[2],"m_uprice") is null,"middle root admitted twice");
                        h.Set("_serverConflict",true);
                        try { Check(Begin(rows[i],"m_uprice") is null,"conflict acquired the middle prefix"); }
                        finally { h.Set("_serverConflict",false); }
                    }
                    var value=11+i; Edit(i,"m_uprice",value.ToString()); expectedTotal+=2*(value-10);
                    Check(h.Submitted.Length==1 && rows[i].ShownMoney.Value.MSellText==Money.Format(2*value),
                        $"independent native Summary line {i} did not paint before first ACK");
                }
                ScopedEnterHarness.Wait(()=>group.ShownMoney.Value.MSellText==Money.Format(expectedTotal) &&
                    panel.SummaryTileSellValue.Text==Money.Format(expectedTotal) && panel.SummaryTileSellDetail.Text.Contains(Money.Format(expectedTotal)),
                    "complete bounded Summary contract and section with A held");
                Check(ReferenceEquals(grid.ItemsSource,source) && rows[0].ShownMoney.Value.MSellText==Money.Format(30) &&
                    Enumerable.Range(1,count-1).All(i=>rows[i].ShownMoney.Value.MSellText==Money.Format(2*(11+i))),
                    "earlier accepted scalar lost its paint");
                var submitted=count;
                var evidence=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
                void Extend(int confirmed,CancellationTokenSource? reader)
                {
                    ScopedEnterHarness.Wait(()=>evidence.Count==confirmed,"collected own Summary receipt prefix");
                    bool ReadIntact()=>reader?.IsCancellationRequested!=true;
                    Check(Begin(rows[0],"m_uprice") is null && Begin(rows[count],"qty") is null && Begin(rows[^1],"m_uprice") is null && ReadIntact(),
                        "same root, unsupported field or missing peer consumed the old reader");
                    if(reader is not null)
                    {
                        var tab=h.Get("_acceptedCellTab")!;
                        var image=tab.GetType().GetField("Image",BindingFlags.NonPublic|BindingFlags.Instance)!;
                        var retained=image.GetValue(tab); image.SetValue(tab,doc);
                        try { Check(Begin(rows[count],"m_uprice") is null && ReadIntact(),"unrelated monetary image consumed the reader"); }
                        finally { image.SetValue(tab,retained); }
                    }
                    var epoch=h.Get("_scopedCellReadbackEpoch");h.Set("_scopedCellReadbackEpoch",Guid.NewGuid());
                    try { Check(Begin(rows[count],"m_uprice") is null && ReadIntact(),"foreign receipt owner acquired input"); }
                    finally { h.Set("_scopedCellReadbackEpoch",epoch); }
                    var keys=evidence.Keys.Cast<object>().ToArray();var old=evidence[keys[0]];
                    if(keys.Length>1) evidence[keys[0]]=evidence[keys[^1]]; else evidence.Remove(keys[0]);
                    try { Check(Begin(rows[count],"m_uprice") is null && ReadIntact(),"missing or substituted receipt acquired input"); }
                    finally { evidence[keys[0]]=old; }
                    if(reader is null)
                    {
                        h.Set("_serverConflict",true);
                        try { Check(Begin(rows[count],"m_uprice") is null,"conflict acquired the pending prefix"); }
                        finally { h.Set("_serverConflict",false); }
                    }
                    var next=Begin(rows[count],"m_uprice")??throw new InvalidOperationException("own ACK blocks independent Summary price");
                    Check(reader is null || reader.IsCancellationRequested,"editor did not relinquish its own unpublished read");
                    next.Text="31"; ScopedEnterHarness.Enter(grid); expectedTotal+=42; submitted++;
                    Check(evidence.Count==confirmed && ReferenceEquals(grid.ItemsSource,source) &&
                        rows[count].ShownMoney.Value.MSellText==Money.Format(62),"new line waited for readback or discarded its native ACK head");
                    if(reader is not null) h.FinishObsoleteRead(reader);
                    ScopedEnterHarness.Wait(()=>group.ShownMoney.Value.MSellText==Money.Format(expectedTotal) &&
                        panel.SummaryTileSellValue.Text==Money.Format(expectedTotal) && panel.SummaryTileSellDetail.Text.Contains(Money.Format(expectedTotal)),
                        "sum of original accepted image and new delta");
                    Check((reader is not null || h.Submitted.Length==confirmed+1) && rows[0].ShownMoney.Value.MSellText==Money.Format(30) &&
                        Enumerable.Range(1,count-1).All(k=>rows[k].ShownMoney.Value.MSellText==Money.Format(2*(11+k))),
                        "independent input waited for the pending tail or displaced its display");
                }
                for(var i=1;i<submitted;i++)
                {
                    h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==i+1,"next ordered native Summary price");
                    var value=i==count ? 31 : 11+i;
                    Check(h.Submitted[i].Intent.ClientSessionId==h.Session && h.Submitted[i].Intent.Changes.Any(d=>
                        d.Target.Id==rows[i].PositionId && d.Target.Field=="price" && d.Expected.Value is 10d && d.Desired.Value is double price && price==value),
                        "wrong native owner, row or price");
                    if(i==continueAt && i<count)
                    {
                        Extend(i,null);
                        if(rejectPending) { submitted=i+1; break; }
                    }
                }
                if(continueAt==count)
                {
                    h.AckNext();
                    var parked=h.HoldConfirmedReadback();
                    if(conflictingReader)
                    {
                        // A real conflict revokes the whole accepted display. Even clearing
                        // the bit cannot recreate the old tab or lend its reader to a new edit.
                        h.Set("_serverConflict",true);
                        Check(Begin(rows[count],"m_uprice") is null && h.Get("_acceptedCellTab") is null &&
                            !parked.IsCancellationRequested && evidence.Count==count,"conflict did not revoke its display without stealing the reader");
                        h.Set("_serverConflict",false);
                        Check(Begin(rows[count],"m_uprice") is null && !parked.IsCancellationRequested &&
                            h.Submitted.Length==count,"revoked Summary owner resurrected without new publication");
                        Console.WriteLine("PASS conflicted Summary reader: rejected price, no new SQL and no stale tab revival");
                        return;
                    }
                    Extend(count,parked);
                    ScopedEnterHarness.Wait(()=>h.Submitted.Length==submitted,"new writer after held Summary read");
                    Check(h.Submitted[^1].Intent.ClientSessionId==h.Session && h.Submitted[^1].Intent.Changes.Any(d=>
                        d.Target.Id==rows[count].PositionId && d.Target.Field=="price" && d.Expected.Value is 10d && d.Desired.Value is 31d),
                        "reader supplied a new writer original");
                }
                h.FinishCrossTab(submitted,unknown,rejectPending);
                Console.WriteLine($"PASS warm КП qty → Summary prices: joint row/section/contract money, FIFO and own Undo; tickets={count}, continueAt={continueAt}, unknown={unknown}, rejectPending={rejectPending}");
                return;
            }
            void ReturnToSummary(bool afterAck=false)
            {
                if(!returnToSummary) return;
                if(!afterAck) ((RadioButton)h.Page.FindName("SummaryModeTab")).IsChecked=true;
                ScopedEnterHarness.Wait(()=>rows[0].PreviewQtyText==NumberText.QtyText(3) &&
                    rows[0].PreviewSalePriceText==Money.Format(12) && rows[0].ShownMoney.Value.MSellText==Money.Format(36) &&
                    group.ShownMoney.Value.MSellText==Money.Format(start+16) &&
                    panel.SummaryTileSellValue.Text==Money.Format(start+16) &&
                    panel.SummaryTileSellDetail.Text.Contains(Money.Format(start+16)),
                    "return Summary retains same-root opposing values, group and contract");
                Check(h.Submitted.Length==(afterAck?2:1) && ReferenceEquals(source,grid.ItemsSource),
                    "return Summary waited for SQL or changed its owner");
                Check(rows[0].QtyRaw==NumberText.QtyText(2) && rows[0].OwnMoney.MSellText!=Money.Format(36) &&
                    Begin(rows[0],"m_uprice") is null,"return Summary cannot replace its original token or enable another editor");
            }
            if(quantityFirst)
            {
                Edit(0,"qty","3");
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && rows[0].ShownMoney.Value.MSellText==Money.Format(30) &&
                    panel.SummaryTileSellValue.Text==Money.Format(start+10),"held Summary quantity and contract");
                ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                var estimateFooter=(TextBlock)h.Page.FindName("MaterialsText");
                ScopedEnterHarness.Wait(()=>a.DisplayAmount==30 && estimateFooter.Text==EstimateVisualPolicy.AmountText(start+10),
                    "Summary quantity painted on warm КП");
                var saleColumn=kp.Columns.Single(c=>c.SortMemberPath=="price");
                Check(ScopedEnterHarness.Begin(kp,b,saleColumn) is null,"quantity prefix must not authorize another root");
                h.Set("_summaryFeedObserved",null);
                Check(ScopedEnterHarness.Begin(kp,a,saleColumn) is null,"wrong feed acquired the quantity prefix");
                h.Set("_summaryFeedObserved",h.Cursor);
                var priceEditor=ScopedEnterHarness.Begin(kp,a,saleColumn)??throw new Exception("Warm КП same-root price waits for Summary qty");
                priceEditor.Text="12"; ScopedEnterHarness.Enter(kp);
                Check(h.Submitted.Length==1 && a.PreviewQtyText==EstimateVisualPolicy.Quantity(3) && a.DisplayAmount==36,
                    "same root quantity and price must paint before first ACK");
                if(returnBeforeLocal && thirdMaterials) OpenThird();
                else if(returnBeforeLocal)
                    h.ReturnBeforeLocal((RadioButton)h.Page.FindName("SummaryModeTab"),host,
                        ()=>rows[0].ShownMoney.Value.MSellText==Money.Format(30) && panel.SummaryTileSellValue.Text==Money.Format(start+10));
                ScopedEnterHarness.Wait(()=>estimateFooter.Text==EstimateVisualPolicy.AmountText(start+16),"same root contract before quantity ACK");
                if(!returnBeforeLocal) OpenThird();
                ReturnToSummary();
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered КП price after Summary qty");
                OpenThird(afterAck:true);
                ReturnToSummary(afterAck:true);
                Check(h.Submitted[1].Intent.ClientSessionId==h.Session && h.Submitted[1].Intent.Changes.Any(d=>
                    d.Target.Id==a.Id && d.Target.Field=="price" && d.Expected.Value is 10d && d.Desired.Value is 12d),
                    "quantity overlay must not replace the exact native price original");
                h.FinishCrossTab(2,unknown,false);
                Console.WriteLine($"PASS warm Summary qty → КП same-root price before ACK; unknown={unknown}");
                return;
            }
            Edit(0,"m_uprice","12");
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && rows[0].ShownMoney.Value.MSellText==Money.Format(24) &&
                panel.SummaryTileSellValue.Text==Money.Format(84),"held Summary A row and contract");
            ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
            var footer=(TextBlock)h.Page.FindName("MaterialsText");
            ScopedEnterHarness.Wait(()=>a.DisplayAmount==24 && footer.Text==EstimateVisualPolicy.AmountText(84),"Summary price visible on warm КП");
            Check(ScopedEnterHarness.Begin(kp,index.MountedPosition(roots[3].Id)!,qty) is null,"missing Summary peer admitted");
            var target=sameRoot?a:b;
            h.Set("_serverConflict",true);
            Check(ScopedEnterHarness.Begin(kp,target,qty) is null,"conflict acquired borrowed price");
            h.Set("_serverConflict",false); h.Set("_summaryFeedObserved",null);
            Check(ScopedEnterHarness.Begin(kp,target,qty) is null,"foreign feed acquired borrowed price");
            h.Set("_summaryFeedObserved",h.Cursor);
            var editor=ScopedEnterHarness.Begin(kp,target,qty)??throw new InvalidOperationException("Warm КП qty waits for Summary price");
            editor.Text="3"; ScopedEnterHarness.Enter(kp);
            Check(h.Submitted.Length==1 && a.PreviewPriceText==EstimateVisualPolicy.Money(12) &&
                a.DisplayAmount==(sameRoot?36m:24m) && b.DisplayAmount==(sameRoot?20m:30m),
                "both native scalars and joint line amount must be visible while A is held");
            if(returnBeforeLocal && thirdMaterials) OpenThird();
            else if(returnBeforeLocal)
                h.ReturnBeforeLocal((RadioButton)h.Page.FindName("SummaryModeTab"),host,
                    ()=>rows[0].ShownMoney.Value.MSellText==Money.Format(24) && panel.SummaryTileSellValue.Text==Money.Format(start+4));
            ScopedEnterHarness.Wait(()=>footer.Text==EstimateVisualPolicy.AmountText(sameRoot?96m:94m),"A+B contract before Summary ACK");
            if(!returnBeforeLocal) OpenThird();
            ReturnToSummary();
            h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered КП B after Summary A");
            OpenThird(afterAck:true);
            ReturnToSummary(afterAck:true);
            Check(h.Submitted[1].Intent.ClientSessionId==h.Session && h.Submitted[1].Intent.Changes.Any(d=>
                d.Target.Id==target.Id && d.Target.Field=="qty" && d.Expected.Value is 2d && d.Desired.Value is 3d),"wrong native owner/original");
            h.FinishCrossTab(2,unknown,false);
            Console.WriteLine($"PASS warm Summary sale price → КП quantity, exact A+B row/contract money and own receipts/Undo; sameRoot={sameRoot}; unknown={unknown}");
            return;
        }
        Edit(0,"qty","3"); ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,$"first held Summary {mode} command");
        Check(rows[0].ShownMoney.Value.MSellText==Money.Format(30),"first sale amount not painted");
        if(mode=="sup") Check(Begin(rows[3],"qty") is null,"supplier leaf without native witness entered held lane");
        Edit(1,"m_uprice","12");
        Check(h.Submitted.Length==1 && rows[1].ShownMoney.Value.MSellText==Money.Format(24) &&
            ReferenceEquals(source,grid.ItemsSource),"second price / line sum not painted before A completed");
        ScopedEnterHarness.Wait(()=>group.ShownMoney.Value.MSellText==Money.Format(94),$"Summary {mode} group sale before ACK");
        h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"second Summary FIFO command");h.AckNext();
        var read=h.HoldConfirmedReadback();
        if(mode=="sup") Check(Begin(rows[3],"m_ucost") is null && !read.IsCancellationRequested,
            "missing supplier witness took ownership from the confirmed reader");
        Edit(2,"m_ucost","7");
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==3,"third Summary command after owned readback");
        Check(read.IsCancellationRequested && ReferenceEquals(source,grid.ItemsSource) &&
            rows[2].ShownMoney.Value.MCostText==Money.Format(14),"new plan / sum lost during reader handoff");
        var expected=new[]{(1L,"qty"),(2L,"price"),(3L,"purchase_price")};
        Check(h.Submitted.Select((c,i)=>c.Intent.Changes.Any(d=>(d.Target.Id,d.Target.Field)==expected[i]) &&
            c.Intent.AtomicGroupId is null).All(x=>x),"expected distinct physical rows, not a group write");
        h.FinishObsoleteRead(read);
        h.RejectNext(unknown:true);
        ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"uncertain terminal Summary command");
        Check(h.Submitted.Length==3,"uncertain SQL was retried");
        Console.WriteLine($"PASS Summary {mode}: real Enter quantities/prices/plans, group/line sums, held SQL and receipt readback.");
    }
}
