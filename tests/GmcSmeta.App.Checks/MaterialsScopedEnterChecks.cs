using System.Data;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// The grid, routed Enter, native adapters, queue tickets and readback handoff are real.
// The harness holds only the SQL writer/reader. Never issue an SQL command.
internal static class MaterialsScopedEnterChecks
{
    internal static void Run()
    {
        Scenario(null); Scenario(false); Scenario(true); Scenario(false,third:true); Scenario(true,third:true); Scenario(true,third:true,rejectMiddle:true);
    }

    private static void Scenario(bool? siblingUnknown,bool third=false,bool rejectMiddle=false)
    {
        const int contract=41, obj=14, system=7;
        var roots=Enumerable.Range(1,4).Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),"Материал "+id,"шт",2,10,20,3,false,""){ SystemId=system }).ToArray();
        var doc=new EstimateDocument(contract,"КП","КП","","","",0,false,false,"",1,4,roots,roots,
            new(contract,"kp","",0,80,0,80,80,0,4)){RoundRows=true,SmrMode="sum",Statistics=new(80,0,0)};
        if(siblingUnknown.HasValue)
        {
            var head=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,80,null,false,""){SystemId=system};
            doc=doc with { Rows=[head,..roots],NativeSectionOrders=new Dictionary<int,int?>{[system]=0},
                NativeSectionSources=new Dictionary<int,long?>{[system]=null},
                NativePositionOrders=roots.ToDictionary(r=>r.Id,r=>(system,(int?)null,(int?)(r.Id-1),(long?)null,(bool?)false)) };
        }
        using var h=new ScopedEnterHarness(doc);
        void Call(string method,params object?[] args) =>
            typeof(EstimateView).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,args);
        void Check(bool result,string detail){if (!result) throw new InvalidOperationException(detail);}
        var tab=(Border)h.Page.FindName("MaterialsPanel"); Call("EnsureMaterialsView");
        h.Set("_estimate",null); h.Page.RetentionCostMode("materials"); h.Set("_estimate",doc);
        var panel=(EstimateMaterialsPanel)tab.Child; var grid=panel.MaterialsGrid;
        var positions=roots.Select(e=>new CostMaterialsPosition(e.Id,system,null,e.Name,e.Unit,2,10,3,null,"","","",false)).ToArray();
        var data=new CostMaterialsData([(system,"Раздел",false,null)],positions,0,null,false);
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        var notes=new Dictionary<(long,string),SqlNoteWriteBaseline>();
        foreach(var r in roots)
        {
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("purchase_price",3),("work_price",null),("area_manual",null)})
                numbers.Add((r.Id,f),ScopedEnterHarness.Number(h.Cursor,contract,obj,r,f,v));
            using var table=new DataTable(); object[] keys=[h.Cursor.ProtocolEpoch,(long)system,(long)obj,
                r.Name,r.Unit,(long)r.Id+100,"","КП","Раздел",""];
            foreach(var key in keys) table.Columns.Add("c"+table.Columns.Count,key.GetType());
            table.Rows.Add(keys); using var reader=table.CreateDataReader();reader.Read();
            notes.Add((r.Id,"cost_note"),new SqlNoteWriteBaseline(reader,contract,r.Id,true,field:"cost_note"));
        }
        var cells=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!
            .GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)
            .Single(c=>c.GetParameters().Length==3).Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),numbers,notes]);
        h.Set("_scopedCells",cells); h.Set("_scopedMaterialsCells",cells);
        h.Set("_scopedMaterialsCursor",h.Cursor);h.Set("_materialsFeedBasis",h.Cursor);h.Set("_materialsFeedObserved",h.Cursor);
        h.Set("_materialsFeedKinds",h.Get("_scopedFeedKinds"));h.Set("_materialsRevision",h.Get("_serverRevision"));
        h.Set("_materialsData",data); Call("MaterialsPrepareCache");Call("MaterialsRebuild",false);
        h.Window.UpdateLayout();
        var rows=grid.Items.OfType<EstimateView.MaterialsRow>().Where(r=>!r.IsSystemHeader).OrderBy(r=>r.PositionId).ToArray();
        DataGridColumn Column(string text)=>grid.Columns.Single(c=>Equals(c.Header,text));
        void Edit(int i,string title,string value)
        {
            var box=ScopedEnterHarness.Begin(grid,rows[i],Column(title))??throw new Exception($"Materials editor unavailable: {i} {title}");
            box.Text=value; ScopedEnterHarness.Enter(grid);
        }
        var source=grid.ItemsSource;
        if(siblingUnknown is bool unknown)
        {
            h.Set("_estimate",null); h.Page.RetentionCostMode("estimate"); h.Set("_estimate",doc);
            var identity=new SqlSectionIdentity(contract,obj,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
            static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
            h.Set("_scopedEstimateIdentity",new SqlEstimateIdentityOriginal(h.Nonce,identity,roots.Select(r=>
                new SqlEstimateIdentityOriginal.Row(r.Id,system,null,null,false,V(r.Name),V(r.Unit),V((long)r.Id+100),V(2d),V(null),V(null),V(null))))
                {EstimateCells=true});
            h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",identity);
            var kp=(DataGrid)h.Page.FindName("EstimateGrid");
            var a=kp.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==roots[0].Id && !r.IsSystem);
            h.Window.Activate();
            var box=ScopedEnterHarness.Begin(kp,a,kp.Columns.Single(c=>c.SortMemberPath=="qty"))??throw new Exception("КП qty A unavailable");
            box.Text="3"; ScopedEnterHarness.Enter(kp);
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && a.DisplayAmount==30 && ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(90),"КП A before held writer");
            ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
            ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(90) && rows[0].LinkedSaleSource?.Qty==3,"warm Materials exact A");
            Check(ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,"Sibling must not admit same A");
            h.Set("_serverConflict",true);
            Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Цена клиенту")) is null,"Conflict must not borrow a warm visit");
            h.Set("_serverConflict",false);
            Edit(1,"Цена клиенту","12");
            ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(94),"A+B exact total before either SQL ACK");
            Check(h.Submitted.Length==1 && ReferenceEquals(source,grid.ItemsSource) && rows[0].PreviewQtyText==NumberText.QtyText(3) &&
                rows[0].PendingAmountText==Money.Format(30) && rows[1].PendingAmountText==Money.Format(24),"Both real entered values/amounts must survive the handoff");
            if(third)
            {
                Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Цена клиенту")) is null &&
                    ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,"C must not overwrite A or B");
                h.Set("_serverConflict",true);
                Check(ScopedEnterHarness.Begin(grid,rows[2],Column("Цена клиенту")) is null,"Conflicting page admits C");
                h.Set("_serverConflict",false);
                var visit=(int)h.Get("_materialsFeedVisit")!;
                h.Set("_materialsFeedVisit",visit+1);
                Check(ScopedEnterHarness.Begin(grid,rows[2],Column("Цена клиенту")) is null,"Another visit borrowed A+B");
                h.Set("_materialsFeedVisit",visit);
                Edit(2,"Цена клиенту","13");
                ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(100) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible && panel.MatContractPreview.Text.Contains("100"),
                    "A+B+C row, tile and contract money before first SQL receipt");
                Check(h.Submitted.Length==1 && rows[0].PreviewQtyText==NumberText.QtyText(3) &&
                    rows[0].PendingAmountText==Money.Format(30) && rows[1].PendingAmountText==Money.Format(24) &&
                    rows[2].PendingAmountText==Money.Format(26) && ReferenceEquals(source,grid.ItemsSource),
                    "Third ticket repainted/lost its already accepted prefix or synchronously dispatched a writer");
            }
            h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"native Materials B after КП A");
            Check(h.Submitted[1].Intent.Changes.Any(d=>d.Target.Id==rows[1].PositionId && d.Target.Field=="price") &&
                h.Submitted.All(c=>c.Intent.ClientSessionId==h.Session) && h.Submitted[0].Intent.OperationId!=h.Submitted[1].Intent.OperationId,
                "Distinct native B ticket and exact session");
            if(third && !rejectMiddle)
            {
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==3,"native C behind B");
                Check(h.Submitted[2].Intent.Changes.Any(d=>d.Target.Id==rows[2].PositionId && d.Target.Field=="price") &&
                    h.Submitted.Select(c=>c.Intent.OperationId).Distinct().Count()==3 && h.Submitted[2].Intent.ClientSessionId==h.Session,
                    "C did not get its own native ticket");
            }
            int expected=third && !rejectMiddle?3:2;
            var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
            if(unknown)
            {
                h.RejectNext(unknown:!rejectMiddle); ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"cross-tab failure collected");
                Check(h.Submitted.Length==expected && h.Get("_serverConflict") is true && history.Select(e=>e.Command.Intent.OperationId).SequenceEqual(h.Submitted.Take(expected-1).Select(c=>c.Intent.OperationId)),
                    "Rejected/unknown step gained Undo, was retried, or dispatched its tail");
            }
            else
            {
                h.AckNext();
                // Observe the actual collector before the queued background reload begins.
                var watch=System.Diagnostics.Stopwatch.StartNew(); var frame=new DispatcherFrame();
                void Poll()
                {
                    if(h.Get("_scopedWritePending") is false || watch.Elapsed>TimeSpan.FromSeconds(5)) frame.Continue=false;
                    else h.Page.Dispatcher.BeginInvoke(DispatcherPriority.Input,(Action)Poll);
                }
                h.Page.Dispatcher.BeginInvoke(DispatcherPriority.Input,(Action)Poll); Dispatcher.PushFrame(frame);
                Check(h.Get("_saveAwaitingReadback") is true && h.Get("_scopedCellReadbacks") is System.Collections.IDictionary proofs && proofs.Count==expected &&
                    history.Select(e=>e.Command.Intent.OperationId).SequenceEqual(h.Submitted.Select(c=>c.Intent.OperationId)),
                    "Exact native receipts, own Undo stack and mandatory reconciliation must all remain in FIFO order");
                var step=history[^1]; var number=(SqlPurchasePriceKeyCommand)step.Command.Adapter;
                Check(number.CreateInverse(h.Session,step.Result,Guid.NewGuid()).Intent.Changes.SequenceEqual(
                    step.Result.Receipt!.Changes.Select(d=>new SqlWriteChange(d.Target,d.After,d.Before))),
                    "Own Undo must restore precisely the tail cell native preimage");
                bool refused=false;
                try { number.CreateInverse(Guid.NewGuid(),step.Result,Guid.NewGuid()); }
                catch(InvalidOperationException) { refused=true; }
                Check(refused,"Foreign session acquired local Undo");
            }
            Console.WriteLine($"PASS warm КП qty → Materials price: exact pending amounts, FIFO and receipt owner; third={third}, failure={unknown}, rejectMiddle={rejectMiddle}");
            return;
        }
        Edit(0,"Пометки","один"); ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"first actual Materials note");
        Edit(1,"Кол-во","5"); Edit(2,"Пометки","два");
        ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(110),"Materials tile before first SQL receipt");
        Check(h.Submitted.Length==1 && rows[0].PendingNoteText=="один" && rows[2].PendingNoteText=="два" &&
            rows[1].PendingAmountText==Money.Format(50) && ReferenceEquals(source,grid.ItemsSource),
            "Independent typed inputs and aggregate must be visible while the first note is held.");
        h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"quantity after note");
        h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==3,"second note after quantity"); h.AckNext();
        var read=h.HoldConfirmedReadback();
        Edit(3,"Цена клиенту","12"); ScopedEnterHarness.Wait(()=>h.Submitted.Length==4,"Materials writer after held ACK/readback");
        Check(read.IsCancellationRequested && ReferenceEquals(source,grid.ItemsSource) && rows[3].PendingAmountText==Money.Format(24),
            "An unpublished own readback must yield to the next independent editor, without erasing its source.");
        var pair=h.Submitted.Where(c=>c.Adapter is SqlSchema32NoteCommand).Select(c=>((SqlSchema32NoteCommand)c.Adapter,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))))).ToArray();
        var after=notes.ToDictionary(k=>k.Key,k=>k.Value);
        foreach(var (_,receipt) in pair)
        {
            var d=receipt.Changes.Single(); var k=(d.Target.Id,d.Target.Field);
            after[k]=after[k].WithConfirmedValue(d.After);
        }
        Check(EstimateView.ConfirmMaterialNoteSeries(pair,after,h.Nonce,h.Cursor,h.Session,true)?.Count==2 &&
            EstimateView.ConfirmMaterialNoteSeries(pair,notes,h.Nonce,h.Cursor,h.Session,true) is null &&
            EstimateView.ConfirmMaterialNoteSeries([pair[0],pair[0]],after,h.Nonce,h.Cursor,h.Session,true) is null &&
            EstimateView.ConfirmMaterialNoteSeries(pair,after,h.Nonce,h.Cursor,Guid.NewGuid(),true) is null,
            "The complete note series requires every distinct own receipt and the matching fresh native postimage.");
        h.FinishObsoleteRead(read);
        h.AckNext();
        Console.WriteLine("PASS Materials: native notes, qty and price, real Enter, immediate row/tile, held writer and owned readback, complete note receipts.");
    }
}
