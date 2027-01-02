using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static class SummaryContractPreviewPublicationChecks
{
    internal static void Run()
    {
        var previous=EstimateUiSettings.CheckProfileDirectory;
        var profile=Path.Combine(Path.GetTempPath(),"summary-contract-label-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
        var host=new Window {Width=1100,Height=550,ShowInTaskbar=false};
        try
        {
            // Same guarded offline view as the existing price-exchange check.
            const string address="Data Source=invalid.invalid;Initial Catalog=master;Integrated Security=true";
            using var conn=new SqlConnection(address);
            var view=new EstimateView(conn,new DocRow(7,1,"kp","KP","","","","",false,0,0,0,0),address);
            var panel=EstimateView.EnsureSummaryView((Border)view.FindName("SummaryPanel"),view);
            view.RetentionCostMode("summary");host.Content=view;host.Show();
            var refreshing=typeof(EstimateView).GetField("_refreshing",BindingFlags.NonPublic|BindingFlags.Instance)!;
            Program.PumpUntil(()=>!(bool)refreshing.GetValue(view)!,"settled offline estimate");
            var paint=typeof(EstimateView).GetMethod("SummaryFillTiles",BindingFlags.NonPublic|BindingFlags.Instance)!;
            var first=new ContractTotals(7,"kp","",20m,100m,20m,120m,144m,24m,1);
            var second=first with {Materials=125m,Smr=25m,Net=150m,Total=180m,Vat=30m,DiscountAmount=2m};
            bool Paint(ContractTotals contract,bool provisional,Func<bool> owner)
            {
                var data=new CostSummaryData([],[],[],[],contract.Smr){DocumentTotals=contract};
                var a=data.Amounts;
                return (bool)paint.Invoke(view,[a.MaterialCost,a.MaterialSell,a.WorkCost,a.WorkSell,data,a,false,0,0,0,null,
                    owner,provisional?contract:null])!;
            }
            Require(Paint(first,true,()=>true),"First provisional summary did not publish.");
            var detail=panel.SummaryTileSellDetail;var tile=panel.SummaryTileSell;
            var detailDescriptor=DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))!;
            var tooltipDescriptor=DependencyPropertyDescriptor.FromProperty(FrameworkElement.ToolTipProperty,typeof(Border))!;
            var details=new List<string>();var tips=new List<object?>();
            EventHandler trackDetail=(_,_)=>details.Add(detail.Text);
            EventHandler trackTip=(_,_)=>tips.Add(tile.ToolTip);
            detailDescriptor.AddValueChanged(detail,trackDetail);tooltipDescriptor.AddValueChanged(tile,trackTip);
            try
            {
                Require(Paint(second,true,()=>true),"Second provisional summary did not publish.");
                var expectedDetail=$"К оплате: {Money.Format(second.Total)} · предварительно";
                var expectedTip=$"Предварительно до сверки: к оплате {Money.Format(second.Total)} ₽, " +
                    $"НДС {Money.Format(second.Vat)} ₽, скидка {Money.Format(second.DiscountAmount)} ₽, СМР {Money.Format(second.Smr)} ₽.";
                Require(details.SequenceEqual([expectedDetail]) && tips.Count==1 && Equals(tips[0],expectedTip) &&
                    detail.Text==expectedDetail && Equals(tile.ToolTip,expectedTip),
                    "A successor provisional frame must write only the final detail and tooltip, never an intermediate ordinary label.");
                details.Clear();tips.Clear();
                Require(!Paint(first,true,()=>false) && details.Count==0 && tips.Count==0 &&
                    detail.Text==expectedDetail && Equals(tile.ToolTip,expectedTip),"A stale owner must not change either label.");
                Require(Paint(second,false,()=>true) && details.Count==1 && tips.Count==1 && detail.Text!=expectedDetail &&
                    !Equals(tile.ToolTip,expectedTip),"Ordinary authoritative paint must still replace both provisional labels.");
            }
            finally {detailDescriptor.RemoveValueChanged(detail,trackDetail);tooltipDescriptor.RemoveValueChanged(tile,trackTip);}
        }
        finally {host.Content=null;host.Close();EstimateUiSettings.CheckProfileDirectory=previous;Directory.Delete(profile,true);}
        Console.WriteLine("PASS Summary provisional sell labels: one final detail and tooltip notification, stale owner refused, ordinary paint retained.");
        foreach (var outcome in new[] { "reject", "unknown", "checkpoint" }) MountedMixedContract(outcome);
    }

    // The local worker must publish the same contractual amounts as Totals
    // for the two real routed Enter commands, with SQL deliberately held.
    // No successful receipt or database image is injected by this fixture.
    private static void MountedMixedContract(string outcome)
    {
        const int contract = 57, obj = 14, system = 7;
        const decimal newQty = 5.555m, newPrice = 42.025m;
        const string form = "kp";
        void Need(bool condition, string detail) =>
            Require(condition, "#797 " + outcome + ": " + detail);
        GridEditInteraction.Install();
        var rules = new TagRules();
        rules.CaptureNativeRow(form, """{"round_rows":true,"vat_top":true}""");
        var terms = new TotalsContract(contract,"kp",form,22m,"percent",0m,4.5m,5m,9m,2.5m);
        TotalsSystem[] systems = [new(system,0m)];
        var inputs = new[] { (Qty:3m, Price:1.005m, Plan:2m), (Qty:2m, Price:12.345m, Plan:5m),
            (Qty:4m, Price:6.25m, Plan:3m) };
        var roots = inputs.Select((v,i)=>new EstimateRow(RowKind.Position,1,i+1,i+1,false,
            (i+1).ToString(),"Узел "+(i+1),"шт",v.Qty,v.Price,Money.Amount(v.Qty,v.Price),v.Plan,false,"")
            {SystemId=system}).ToArray();
        ContractTotals Total(decimal qty, decimal price) =>
            Totals.CalculateOne(rules,terms,systems,roots.Select(r=>new TotalsPosition(
                system,r.Id==1?qty:r.Qty,r.Id==2?price:r.Price,0m,false,false)).ToArray(),roots.Length);
        var original=Total(roots[0].Qty,roots[1].Price);
        var afterA=Total(newQty,roots[1].Price);
        var afterBoth=Total(newQty,newPrice);
        Need(original.Smr>0 && original.Vat>0 && original.DiscountAmount>0 && original.Transport==5m &&
            original.Pnr==9m && afterA.Total!=original.Total && afterBoth.Total!=afterA.Total &&
            afterBoth.Smr!=original.Smr && afterBoth.Vat!=original.Vat && afterBoth.DiscountAmount!=original.DiscountAmount,
            "fixture must exercise nonzero arithmetic and distinct provisional totals");
        var head=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0m,0m,original.Materials,null,false,"")
            {SystemId=system,SystemSmrBasis=(0m,null)};
        var doc=new EstimateDocument(contract,"КП","КП","","",form,terms.VatRate,true,false,"",1,roots.Length,
            [head,..roots],roots,original)
        {
            RoundRows=true,RowRounding=rules.RowRounding(form),SmrMode=terms.SmrMode,SmrPercent=terms.SmrPercent,
            Statistics=EstimateReader.Statistics(original),SupportsFinalDiscount=true,
            NativeSectionOrders=new Dictionary<int,int?>{[system]=0},
            NativeSectionSources=new Dictionary<int,long?>{[system]=null},
            NativePositionOrders=roots.ToDictionary(r=>r.Id,r=>(system,(int?)null,(int?)(r.Id-1),(long?)null,(bool?)false))
        };
        using var h=new ScopedEnterHarness(doc);
        var page=h.Page;
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        object? Call(string method,params object?[] args)=>
            typeof(EstimateView).GetMethod(method,flags)!.Invoke(page,args);
        object? Member(object value,string name)=>
            value.GetType().GetField(name,flags)?.GetValue(value)??value.GetType().GetProperty(name,flags)?.GetValue(value);
        var panel=EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"),page);
        h.Set("_estimate",null);page.RetentionCostMode("summary");
        h.WaitMountedCostGrid(panel.SummaryGrid);h.Set("_estimate",doc);
        var grid=panel.SummaryGrid;
        var records=roots.Select(r=>new CostSummaryRow(r.Id,system,r.Name,r.Unit,r.Qty,"",
            r.Qty*r.PurchasePrice!.Value,r.Amount,0m,0m,false,false,true,true,
            r.PurchasePrice,r.Price,null,null,false,r.PurchasePrice,false,false)
            {ProcurementIdentityKnown=true}).ToArray();
        using var conn=new SqlConnection((string)h.Get("_sqlConnectionString")!);
        var data=new CostSummaryData([(system,"Раздел",false)],records,[],[],original.Smr)
            {Origin=CostSummaryOrigin.From(conn,contract),DocumentTotals=original,
                RoundClientRows=true,RowRounding=doc.RowRounding};
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var r in roots)
            foreach(var (f,v) in new (string,double?)[]{("qty",(double)r.Qty),("price",(double)r.Price),
                ("purchase_price",(double?)r.PurchasePrice),("work_price",null),("area_manual",null)})
                numbers.Add((r.Id,f),ScopedEnterHarness.Number(h.Cursor,contract,obj,r,f,v,noCatalog:true,form:form));
        var factory=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!
            .GetConstructors(flags).Single(c=>c.GetParameters().Length==3);
        var cells=factory.Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),numbers,
            new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        h.Set("_scopedCells",cells);h.Set("_scopedSummaryNumbers",cells);
        h.Set("_scopedSummarySuppliers",roots.ToDictionary(r=>(long)r.Id,r=>
            new SqlServerCostSummary.SummarySupplierWitness(0,null,"",null,system,obj,r.Name,r.Unit,form,null)));
        h.Set("_scopedSummaryTotalsRules",rules);
        foreach(var key in new[]{"_scopedSummaryOwner","_scopedSummaryCursor","_summaryFeedObserved","_summaryFeedBasis"})
            h.Set(key,h.Cursor);
        h.Set("_summaryFeedKinds",h.Get("_scopedFeedKinds"));h.Set("_summaryRevision",h.Get("_serverRevision"));
        h.Set("_summaryMode","kp");h.Set("_summarySort","kp");h.Set("_costSummaryData",data);
        Call("SummaryRebuild",false,null);
        h.Window.Activate();h.Window.UpdateLayout();
        var source=grid.ItemsSource;
        var baseline=h.Get("_summaryAggregateBaseline");
        var rows=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.IsPositionRow).OrderBy(r=>r.PositionId).ToArray();
        Need(rows.Length==roots.Length && baseline is not null && ReferenceEquals(h.Get("_estimate"),doc) &&
            ReferenceEquals(h.Get("_scopedCursor"),h.Get("_scopedSummaryOwner")) &&
            ReferenceEquals(h.Get("_scopedCursor"),h.Get("_scopedSummaryCursor")) &&
            Equals(h.Get("_publishedEstimateRevision"),h.Get("_summaryRevision")) &&
            ReferenceEquals(data.DocumentTotals,doc.Totals) && h.Submitted.Length==0,
            "opening did not own the exact shared monetary checkpoint");
        var oldDetail=panel.SummaryTileSellDetail.Text;var oldTip=panel.SummaryTileSell.ToolTip;
        var oldGross=panel.SummaryTileSellValue.Text;var oldWork=panel.SummaryTileWorkDetail.Text;
        var oldMat=panel.SummaryTileMatValue.Text;
        string Detail(ContractTotals totals)=>$"К оплате: {Money.Format(totals.Total)} · предварительно";
        string Tip(ContractTotals totals)=>$"Предварительно до сверки: к оплате {Money.Format(totals.Total)} ₽, " +
            $"НДС {Money.Format(totals.Vat)} ₽, скидка {Money.Format(totals.DiscountAmount)} ₽, СМР {Money.Format(totals.Smr)} ₽.";
        bool Provisional(ContractTotals totals)=>
            panel.SummaryTileSellDetail.Text==Detail(totals) && Equals(panel.SummaryTileSell.ToolTip,Tip(totals)) &&
            panel.SummaryTileMatValue.Text==Money.Format(totals.Materials) &&
            panel.SummaryTileWorkDetail.Text.Contains("СМР по смете: "+Money.Format(totals.Smr));
        bool ConfirmedTiles()=>panel.SummaryTileSellDetail.Text==oldDetail && Equals(panel.SummaryTileSell.ToolTip,oldTip) &&
            panel.SummaryTileSellValue.Text==oldGross && panel.SummaryTileWorkDetail.Text==oldWork &&
            panel.SummaryTileMatValue.Text==oldMat;
        void Enter(EstimateView.SummaryRow row,string key,string text)
        {
            var col=grid.Columns.Single(c=>c.SortMemberPath==key);
            grid.ScrollIntoView(row,col);h.Window.UpdateLayout();
            Need(ScopedEnterHarness.VisibleCell(grid,row,col) is not null,"actual editor not mounted: "+key);
            var box=ScopedEnterHarness.Begin(grid,row,col);
            Need(box is not null && ReferenceEquals(grid.CurrentCell.Item,row) &&
                ReferenceEquals(grid.CurrentCell.Column,col),"actual routed editor refused: "+key);
            box!.Text=text;ScopedEnterHarness.Enter(grid);h.Window.UpdateLayout();
            ScopedEnterHarness.Wait(()=>!GridEditInteraction.HasLayoutBlockingEdit(grid),"#797 actual Enter retired");
        }
        bool Command(SqlWritePreparedCommand? command,long id,string field,double old,double next)=>
            command?.Adapter is SqlPurchasePriceKeyCommand && command.Intent.ClientSessionId==h.Session &&
            command.Intent.ProtocolEpoch==h.Cursor.ProtocolEpoch && command.Intent.AtomicGroupId is null &&
            command.Intent.Changes.Count(c=>c.Target.Field==field)==1 &&
            command.Intent.Changes.Any(c=>c.Target.Id==id && c.Target.Field==field &&
                c.Expected.MatchesNative(old) && c.Desired.MatchesNative(next));
        void Describe(string phase)=>Console.WriteLine($"#797 {outcome} {phase} submitted={h.Submitted.Length} detail={panel.SummaryTileSellDetail.Text} " +
            $"mat={panel.SummaryTileMatValue.Text} work={panel.SummaryTileWorkDetail.Text} expected_first={Detail(afterA)} expected_pair={Detail(afterBoth)}");

        Enter(rows[0],"qty","5.555");
        var watch=System.Diagnostics.Stopwatch.StartNew();
        Program.PumpUntil(()=>h.Submitted.Length==1 && Provisional(afterA) || watch.Elapsed>=TimeSpan.FromSeconds(8),"#797 first exact local contractual frame");
        Describe("first");
        Need(h.Submitted.Length==1 && Provisional(afterA) &&
            Command(h.Submitted[0],1,"qty",(double)roots[0].Qty,(double)newQty) &&
            rows[0].ShownMoney.Value.MSellText==Money.Format(Money.Amount(newQty,roots[0].Price)),
            "first quantity did not publish the exact canonical estimate/summary contract while SQL is held");
        var first=h.Submitted.Single();
        Enter(rows[1],"m_uprice","42.025");
        var burst=h.Get("_scopedCellBurst");
        Need(burst is not null,"second independent price lost the owned FIFO");
        SqlWritePreparedCommand[] Accepted()=>
            ((System.Collections.IEnumerable)Member(burst!,"Accepted")!).Cast<object>()
                .Select(x=>Member(x,"Command")).OfType<SqlWritePreparedCommand>().ToArray();
        bool Pair()
        {
            var accepted=Accepted();
            return ReferenceEquals(burst,h.Get("_scopedCellBurst")) && accepted.Length==2 &&
                ReferenceEquals(accepted[0],first) && Command(accepted[1],2,"price",(double)roots[1].Price,(double)newPrice) &&
                h.Submitted.Length==1 && Provisional(afterBoth) &&
                rows[0].ShownMoney.Value.MSellText==Money.Format(Money.Amount(newQty,roots[0].Price)) &&
                rows[1].ShownMoney.Value.MSellText==Money.Format(Money.Amount(roots[1].Qty,newPrice));
        }
        watch.Restart();
        Program.PumpUntil(()=>Pair() || watch.Elapsed>=TimeSpan.FromSeconds(8),"#797 joint quantity and independent price contractual frame");
        Describe("pair");
        Need(Pair() && ReferenceEquals(source,grid.ItemsSource) && ReferenceEquals(baseline,h.Get("_summaryAggregateBaseline")) &&
            ReferenceEquals(doc,h.Get("_estimate")) && ReferenceEquals(data,h.Get("_costSummaryData")) &&
            data.Rows[0].Qty==roots[0].Qty && data.Rows[1].UPrice==roots[1].Price,
            "joint frame disagreed by cents, fabricated dispatch or changed confirmed source");
        var actualInputs=Accepted().Select(c=>c.Intent.Changes).ToArray();
        EstimateDocument? shared=null;
        var exact=SqlServerCostSummary.PreviewContract(doc,data,actualInputs,default,share:d=>shared=d);
        Need(exact==afterBoth && shared?.Totals==afterBoth,
            "actual immutable admitted native commands do not produce the independently calculated Totals");
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
        Need(history.Count==0,"a provisional display invented Undo");
        Console.WriteLine($"#797_MOUNTED_PAIR outcome={outcome} exact_total={afterBoth.Total} vat={afterBoth.Vat} discount={afterBoth.DiscountAmount} smr={afterBoth.Smr} transport={afterBoth.Transport} pnr={afterBoth.Pnr} submitted=1 typed=2");

        if(outcome=="checkpoint")
        {
            // Model a newly observed estimate revision while the actual
            // Summary cursor and two admitted native commands remain held.
            // Reevaluate through the production worker, not a direct tile paint.
            h.Set("_publishedEstimateRevision","different-estimate-checkpoint");
            Call("RefreshSummaryMoneyDrafts",baseline,false);
            watch.Restart();
            Program.PumpUntil(()=>ConfirmedTiles() || watch.Elapsed>=TimeSpan.FromSeconds(8),"#797 revoke mismatched monetary checkpoint");
            Describe("revoked");
            Need(ConfirmedTiles() && h.Submitted.Length==1 && Accepted().Length==2 &&
                ReferenceEquals(source,grid.ItemsSource) && history.Count==0 &&
                ReferenceEquals(doc,h.Get("_estimate")) && ReferenceEquals(data,h.Get("_costSummaryData")),
                "checkpoint loss retained a contractual forecast, requeued or rewrote the confirmed source");
        }
        var unknown=outcome=="unknown";
        h.RejectNext(unknown);
        ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false && ConfirmedTiles(),
            "#797 terminal refusal/unknown withdraws contractual forecast");
        var ledger=(CellEditRecoveryLedger)h.Get("_cellRecovery")!;
        var failures=ledger.Snapshot();
        Need(h.Submitted.Length==1 && history.Count==0 && ConfirmedTiles() &&
            ReferenceEquals(doc,h.Get("_estimate")) && ReferenceEquals(data,h.Get("_costSummaryData")) &&
            failures.Any(f=>!f.UnknownCommit && f.Edit.Field=="price" && f.Edit.PositionIds.SequenceEqual([2L])) &&
            (unknown ? h.Get("_scopedUnresolved") is not null :
                failures.Any(f=>!f.UnknownCommit && f.Edit.Field=="qty" && f.Edit.PositionIds.SequenceEqual([1L]))),
            "terminal failure lost native recovery, changed confirmed basis or invented ACK/Undo/replay");
        ledger.Acknowledge(failures); // Only this fixture's local known recovery.
        Console.WriteLine($"PASS #797 MOUNTED_CONTRACT outcome={outcome} exact_totals=true actual_qty_price=true provisional=true withdrawn=true no_ack_undo_replay=true sql=NONE");
    }

    internal static void RunFinalDiscount()
    {
        foreach(var outcome in new[]{"confirm","reject","unknown","zero","displaced"}) FinalDiscountScenario(outcome);
    }

    private static void FinalDiscountScenario(string outcome)
    {
        const int id=27,obj=14,system=7;
        const decimal net=1234.57m,oldRate=5.125m;
        var rate=outcome=="zero"?0m:12.345678901m;
        var oldPaid=DiscountPolicy.Payable(net,oldRate);
        var totals=new ContractTotals(id,"kp","kp",20m,net,0m,net,oldPaid,Money.VatIncluded(oldPaid,20m),1,
            DiscountPercent:oldRate,DiscountAmount:DiscountPolicy.Amount(net,oldRate));
        var root=new EstimateRow(RowKind.Position,1,1,31,false,"1","QA","m",1m,net,net,100m,false,""){SystemId=system};
        var doc=new EstimateDocument(id,"Fixture","","","","kp",20m,false,false,"",1,1,[root],[root],totals)
            {RoundRows=true,SmrMode="sum",SupportsFinalDiscount=true,Statistics=new(net,0m,0m)};
        using var h=new ScopedEnterHarness(doc);
        var page=h.Page;
        const BindingFlags priv=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(EstimateView);
        var panel=EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"),page);
        h.Set("_estimate",null);page.RetentionCostMode("summary");
        h.WaitMountedCostGrid(panel.SummaryGrid);h.Set("_estimate",doc);
        var cs=(string)h.Get("_sqlConnectionString")!;
        using var conn=new SqlConnection(cs);
        var original=new SqlContractDiscountCommand.Original(h.Cursor.ProtocolEpoch,id,obj,0,"",null,(double)oldRate,[],"fixture")
            {Standalone=new(new(null,null,null,"kp"),totals)};
        h.Set("_scopedDiscountOriginal",original);
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind,SqlContractDiscountCommand.FixtureKind};
        h.Set("_scopedFeedKinds",kinds);h.Set("_summaryFeedKinds",kinds);
        foreach(var key in new[]{"_scopedSummaryOwner","_scopedSummaryCursor","_summaryFeedObserved","_summaryFeedBasis"})h.Set(key,h.Cursor);
        var record=new CostSummaryRow(root.Id,system,root.Name,root.Unit,1m,"",100m,net,0m,0m,
            false,false,true,true,100m,net,null,null,false,100m,false,false){ProcurementIdentityKnown=true};
        var data=new CostSummaryData([(system,"system",false)],[record],[],[],0)
            {Origin=CostSummaryOrigin.From(conn,id),DocumentTotals=totals,RoundClientRows=true};
        h.Set("_costSummaryData",data);h.Set("_summaryRevision",h.Get("_serverRevision"));
        h.Set("_summaryMode","kp");h.Set("_summarySort","kp");
        type.GetMethod("SummaryRebuild",priv)!.Invoke(page,[false,null]);
        h.Window.Activate();h.Window.UpdateLayout();
        var rows=panel.SummaryGrid.ItemsSource;var projection=h.Get("_summaryAggregateBaseline");
        var oldDetail=panel.SummaryTileSellDetail.Text;var oldTip=panel.SummaryTileSell.ToolTip;
        var gross=panel.SummaryTileSellValue.Text;var cost=panel.SummaryTileCostValue.Text;
        Require(oldDetail.Contains(Money.Format(oldPaid)) && oldPaid!=net &&
            (bool)type.GetMethod("ScopedDiscountReady",priv)!.Invoke(page,[doc])!,"exact warm discount owner was not ready");
        var input=EstimateDiscountInput.FromPercent(new(net,oldPaid,net,0m,false,oldRate,true),true,rate,false,false)!;
        var paid=DiscountPolicy.Payable(net,rate);
        var expected=totals with {Total=paid,Vat=Money.VatIncluded(paid,totals.VatRate),
            DiscountAmount=DiscountPolicy.Amount(net,rate),DiscountPercent=rate};
        var task=(Task)type.GetMethod("ApplyScopedDiscountAsync",priv)!.Invoke(page,
            [doc,input,cs,id,(Func<bool>)(()=>ReferenceEquals(doc,h.Get("_estimate")))])!;
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"native final discount held");
        var command=h.Submitted.Single();var native=command.Intent.Changes.Single();
        Require(command.Adapter is SqlContractDiscountCommand && native.Target.Field=="discount_percent" &&
            native.Expected.MatchesNative((double)oldRate) && native.Desired.MatchesNative((double)rate) &&
            panel.SummaryTileSellDetail.Text.Contains(Money.Format(paid)) &&
            panel.SummaryTileSell.ToolTip?.ToString()?.Contains(Money.Format(expected.Vat))==true &&
            panel.SummaryTileSellValue.Text==gross && panel.SummaryTileCostValue.Text==cost &&
            ReferenceEquals(rows,panel.SummaryGrid.ItemsSource) && ReferenceEquals(projection,h.Get("_summaryAggregateBaseline")),
            "native rate, immediate payable or unchanged Summary rows/cost/gross");
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
        Require(history.Count==0,"preview invented Undo");
        if(outcome is "reject" or "unknown" or "displaced")
        {
            if(outcome=="displaced")
            {
                h.Set("_summaryFeedVisit",(int)h.Get("_summaryFeedVisit")!+1);
                panel.SummaryTileSellDetail.Text="New visit";panel.SummaryTileSell.ToolTip="New visit";
            }
            h.RejectNext(outcome=="unknown");
            ScopedEnterHarness.Wait(()=>task.IsCompleted,"native refusal/unknown finished");
            task.GetAwaiter().GetResult();
            Require(h.Submitted.Length==1 && history.Count==0 &&
                panel.SummaryTileSellDetail.Text==(outcome=="displaced"?"New visit":oldDetail) &&
                Equals(panel.SummaryTileSell.ToolTip,outcome=="displaced"?"New visit":oldTip) &&
                panel.SummaryTileSellValue.Text==gross && panel.SummaryTileCostValue.Text==cost,
                "failed/unknown discount left stale payable or replayed/erased another visit");
        }
        else
        {
            h.AckNext();
            ScopedEnterHarness.Wait(()=>task.IsCompleted,"own discount receipt followed by offline readback attempt");
            task.GetAwaiter().GetResult();
            Require(history.Any(step=>ReferenceEquals(step.Command,command) &&
                SqlWriteReceipt.IsConfirmed(h.Session,command.Intent,step.Result)),"missing own discount receipt");
            // Controlled authoritative paint after the held writer's terminal
            // receipt. No live SQL readback is claimed by this offline fixture.
            var persisted=original with {Rate=(double)rate,Standalone=original.Standalone! with {Totals=expected}};
            SqlContractDiscountCommand.RequireStandalonePersisted(original,rate,persisted);
            var observed=data with {DocumentTotals=expected};
            h.Set("_estimate",doc with {Totals=expected});h.Set("_scopedDiscountOriginal",persisted);
            h.Set("_scopedCursor",h.Cursor);h.Set("_scopedReadNonce",h.Nonce);h.Set("_costSummaryData",observed);
            var a=observed.Amounts;
            var paint=type.GetMethod("SummaryFillTiles",priv)!;
            Require((bool)paint.Invoke(page,[a.MaterialCost,a.MaterialSell,a.WorkCost,a.WorkSell,observed,a,false,0,1,1,null,
                (Func<bool>)(()=>true),null])!,"authoritative Summary paint refused");
            Require((rate==0m ? !panel.SummaryTileSellDetail.Text.Contains("К оплате") :
                panel.SummaryTileSellDetail.Text.Contains(Money.Format(paid)) && !panel.SummaryTileSellDetail.Text.Contains("предварительно")) &&
                panel.SummaryTileSellValue.Text==gross && panel.SummaryTileCostValue.Text==cost,
                "confirmed or cleared payable label was not canonical");
        }
        Console.WriteLine("PASS Summary final discount held FIFO: "+outcome+"; exact payable, receipt/rollback, gross/cost unchanged");
    }

    private static void Require(bool ok,string message)
    {if(!ok)throw new InvalidOperationException(message);}
}
