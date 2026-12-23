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
        Scenario(null); Scenario(false); Scenario(true); Scenario(false,3);
        Scenario(false,9); Scenario(true,9); Scenario(true,9,rejectMiddle:true);
        Scenario(false,2,resume:true); Scenario(false,9,resume:true); Scenario(true,9,resume:true);
        Scenario(false,3,mixedAfter:1); Scenario(true,3,mixedAfter:1); Scenario(true,9,rejectMiddle:true,mixedAfter:2);
        Scenario(false,reverse:true); Scenario(true,reverse:true);
    }

    private static void Scenario(bool? siblingUnknown,int count=2,bool rejectMiddle=false,bool resume=false,int mixedAfter=0,bool reverse=false)
    {
        const int contract=41, obj=14, system=7;
        var n=Math.Max(4,count+1); var start=20m*n;
        var roots=Enumerable.Range(1,n).Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),"Материал "+id,"шт",2,10,20,3,false,""){ SystemId=system }).ToArray();
        var doc=new EstimateDocument(contract,"КП","КП","","","",0,false,false,"",1,n,roots,roots,
            new(contract,"kp","",0,start,0,start,start,0,n)){RoundRows=true,SmrMode="sum",Statistics=new(start,0,0)};
        if(siblingUnknown.HasValue)
        {
            var head=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,start,null,false,""){SystemId=system};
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
        void Finish(int expected,bool unknown,bool rejectMiddle)
        {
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
            if(reverse)
            {
                // In production the warm displayed КП has its mounted identity index;
                // this fixture assigned its snapshot without running the native opener.
                var index=(EstimateRowViewIndex)typeof(EstimateView).GetProperty("RowViewIndex",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(h.Page)!;
                _=index.ByPositionId;
                var b=index.MountedPosition(roots[1].Id)!;var qty=kp.Columns.Single(c=>c.SortMemberPath=="qty");
                h.Set("_estimate",null); ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true; h.Set("_estimate",doc);
                Edit(0,"Цена клиенту","12");
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && panel.MatContractPreview.Visibility==Visibility.Visible &&
                    panel.MatTileRevValue.Text==Money.Format(start+4),"held native Materials A price and prepared contract image");
                ((RadioButton)h.Page.FindName("EstimateModeTab")).IsChecked=true;
                var footer=(TextBlock)h.Page.FindName("MaterialsText");
                ScopedEnterHarness.Wait(()=>a.DisplayAmount==24 && footer.Text==EstimateVisualPolicy.AmountText(start+4),"A price on warm КП");
                Check(ScopedEnterHarness.Begin(kp,a,qty) is null,"Material A cannot lend its own root");
                h.Set("_serverConflict",true);
                Check(ScopedEnterHarness.Begin(kp,b,qty) is null,"Conflict admits a cost → КП price prefix");
                h.Set("_serverConflict",false);
                var seen=h.Get("_materialsFeedObserved"); h.Set("_materialsFeedObserved",null);
                Check(ScopedEnterHarness.Begin(kp,b,qty) is null,"Foreign checkpoint lent its price");
                h.Set("_materialsFeedObserved",seen);
                var edit=ScopedEnterHarness.Begin(kp,b,qty)??throw new Exception("Independent КП qty B waits for material A");
                edit.Text="3"; ScopedEnterHarness.Enter(kp);
                Check(h.Submitted.Length==1 && a.DisplayAmount==24 && b.DisplayAmount==30 && a.PreviewPriceText==EstimateVisualPolicy.Money(12),
                    "A+B not painted before A ACK");
                ScopedEnterHarness.Wait(()=>footer.Text==EstimateVisualPolicy.AmountText(start+14),"A+B exact КП monetary footer while A held");
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered КП B qty after Materials A");
                Check(h.Submitted[1].Intent.Changes.Any(d=>d.Target.Id==b.Id && d.Target.Field=="qty") &&
                    h.Submitted[1].Intent.ClientSessionId==h.Session,"Reverse transfer lost B's native target or owner");
                Finish(2,unknown,false);
                Console.WriteLine($"PASS warm Materials price → КП qty, real A+B amounts, receipt and own Undo; unknown={unknown}");
                return;
            }
            var box=ScopedEnterHarness.Begin(kp,a,kp.Columns.Single(c=>c.SortMemberPath=="qty"))??throw new Exception("КП qty A unavailable");
            box.Text="3"; ScopedEnterHarness.Enter(kp);
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && a.DisplayAmount==30 && ((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(start+10),"КП A before held writer");
            ((RadioButton)h.Page.FindName("MaterialsModeTab")).IsChecked=true;
            ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(start+10) && rows[0].LinkedSaleSource?.Qty==3,"warm Materials exact A");
            Check(ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,"Sibling must not admit same A");
            h.Set("_serverConflict",true);
            Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Цена клиенту")) is null,"Conflict must not borrow a warm visit");
            h.Set("_serverConflict",false);
            Edit(1,"Цена клиенту","12");
            ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(start+14),"A+B exact total before either SQL ACK");
            Check(h.Submitted.Length==1 && ReferenceEquals(source,grid.ItemsSource) && rows[0].PreviewQtyText==NumberText.QtyText(3) &&
                rows[0].PendingAmountText==Money.Format(30) && rows[1].PendingAmountText==Money.Format(24),"Both real entered values/amounts must survive the handoff");
            var targetTotal=start+14;
            for(var i=2;i<count;i++)
            {
                if(i==2)
                {
                    Check(ScopedEnterHarness.Begin(grid,rows[1],Column("Цена клиенту")) is null &&
                        ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,"Tail must not overwrite A or B");
                    h.Set("_serverConflict",true);
                    Check(ScopedEnterHarness.Begin(grid,rows[i],Column("Цена клиенту")) is null,"Conflicting page admits tail");
                    h.Set("_serverConflict",false);
                    var visit=(int)h.Get("_materialsFeedVisit")!;
                    h.Set("_materialsFeedVisit",visit+1);
                    Check(ScopedEnterHarness.Begin(grid,rows[i],Column("Цена клиенту")) is null,"Another visit borrowed prefix");
                    h.Set("_materialsFeedVisit",visit);
                }
                if(i==count-1 && i>3)
                {
                    // Same count and same grid, but one middle paint no longer
                    // belongs to its ticket. Do not silently drop it from the proof.
                    var paints=(System.Collections.IDictionary)h.Get("_materialsSalePreviews")!;
                    object Key(int k)=>paints.Keys.Cast<object>().Single(o=>o is System.Runtime.CompilerServices.ITuple t && ReferenceEquals(t[0],rows[k]));
                    var key=Key(2);var keep=paints[key];paints[key]=paints[Key(3)];
                    try { Check(ScopedEnterHarness.Begin(grid,rows[i],Column("Цена клиенту")) is null,"Substituted middle paint admitted a new price"); }
                    finally { paints[key]=keep; }
                    Check(ScopedEnterHarness.Begin(grid,rows[3],Column("Цена клиенту")) is null,"Previously admitted middle root reopened");
                }
                Edit(i,"Цена клиенту",(11+i).ToString());
                targetTotal+=2*(i+1);
                Check(h.Submitted.Length==1 && rows[i].PendingAmountText==Money.Format(2*(11+i)),
                    "Real input waited for the held writer or did not immediately paint its amount "+i);
            }
            if(count>2)
            {
                ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(targetTotal) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible && panel.MatContractPreview.Text.Contains(Money.Format(targetTotal)),
                    "Complete row, tile and contract money before first SQL receipt");
                Check(ReferenceEquals(source,grid.ItemsSource) && rows[0].PreviewQtyText==NumberText.QtyText(3) &&
                    rows[0].PendingAmountText==Money.Format(30) &&
                    Enumerable.Range(1,count-1).All(i=>rows[i].PendingAmountText==Money.Format(2*(11+i))),
                    "Earlier ticket lost its display");
            }
            int expected=mixedAfter!=0 ? (rejectMiddle ? mixedAfter+1 : count+1) : rejectMiddle ? (count+1)/2 : count;
            for(var i=1;i<expected;i++)
            {
                h.AckNext(); ScopedEnterHarness.Wait(()=>h.Submitted.Length==i+1,"next ordered native price "+i);
                Check(h.Submitted[i].Intent.Changes.Any(d=>d.Target.Id==rows[i].PositionId && d.Target.Field=="price") &&
                    h.Submitted[i].Intent.ClientSessionId==h.Session && h.Submitted.Select(c=>c.Intent.OperationId).Distinct().Count()==i+1,
                    "Incorrect native operation/session/order");
                if(i==1 && count>2) Check(ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null,
                    "First ACK must not grant an overlapping editor");
                if(i==mixedAfter)
                {
                    var prefix=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
                    ScopedEnterHarness.Wait(()=>prefix.Count==i,"collector published exact ordered ACK head");
                    var epoch=h.Get("_scopedCellReadbackEpoch");h.Set("_scopedCellReadbackEpoch",Guid.NewGuid());
                    try { Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null,"Foreign ACK epoch admitted D"); }
                    finally { h.Set("_scopedCellReadbackEpoch",epoch); }
                    var keys=prefix.Keys.Cast<object>().ToArray();var evidence=prefix[keys[0]];
                    if(keys.Length>1) prefix[keys[0]]=prefix[keys[1]]; else prefix.Remove(keys[0]);
                    try { Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null,"Missing/substituted native ACK admitted D"); }
                    finally { prefix[keys[0]]=evidence; }
                    h.Set("_serverConflict",true);
                    Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null,"Conflicting mixed head admitted D");
                    h.Set("_serverConflict",false);
                    Edit(count,"Цена клиенту","31"); targetTotal+=42;
                    Check(h.Submitted.Length==i+1 && rows[count].PendingAmountText==Money.Format(62),
                        "Waiting for a pending SQL operation before painting the independent native price");
                    ScopedEnterHarness.Wait(()=>panel.MatTileRevValue.Text==Money.Format(targetTotal) &&
                        panel.MatContractPreview.Visibility==Visibility.Visible && panel.MatContractPreview.Text.Contains(Money.Format(targetTotal)),
                        "Shared row/tile/contract projection of ACK head and pending tail");
                    Check(prefix.Count==i && h.Submitted.Length==i+1 && ReferenceEquals(source,grid.ItemsSource) &&
                        rows[0].PendingAmountText==Money.Format(30) && Enumerable.Range(1,count-1).All(j=>
                            rows[j].PendingAmountText==Money.Format(2*(11+j))),"Mixed series lost native A, pending tail or receipt order");
                }
            }
            if(resume)
            {
                h.AckNext();
                var parked=h.HoldConfirmedReadback();
                var proof=(System.Collections.IDictionary)h.Get("_scopedCellReadbacks")!;
                Check(proof.Count==count && ScopedEnterHarness.Begin(grid,rows[0],Column("Цена клиенту")) is null &&
                    !parked.IsCancellationRequested,"An overlapping editor consumed the parked reader");
                var key=proof.Keys.Cast<object>().First();var saved=proof[key];
                proof.Remove(key);
                try { Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null && !parked.IsCancellationRequested,
                    "Missing retained receipt consumed the parked reader"); }
                finally { proof.Add(key,saved); }
                h.Set("_serverConflict",true);
                Check(ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту")) is null && !parked.IsCancellationRequested,
                    "Conflicting visit consumed the parked reader");
                h.Set("_serverConflict",false);
                var next=ScopedEnterHarness.Begin(grid,rows[count],Column("Цена клиенту"))??throw new Exception("Own readback blocks fresh native price");
                Check(parked.IsCancellationRequested && ReferenceEquals(source,grid.ItemsSource),"Editor did not supersede its own reader");
                next.Text="31"; ScopedEnterHarness.Enter(grid); expected++;
                Check(rows[count].PendingAmountText==Money.Format(62) && proof.Count==count,
                    "New price did not paint before the prior reader had to relinquish its worker");
                h.FinishObsoleteRead(parked);
                targetTotal+=42;
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==expected && panel.MatTileRevValue.Text==Money.Format(targetTotal) &&
                    panel.MatContractPreview.Visibility==Visibility.Visible && panel.MatContractPreview.Text.Contains(Money.Format(targetTotal)),
                    "Complete post-ACK money from exact prefix plus new price");
                Check(h.Submitted[^1].Intent.Changes.Any(d=>d.Target.Id==rows[count].PositionId && d.Target.Field=="price") &&
                    rows[count].PendingAmountText==Money.Format(62) && rows[0].PendingAmountText==Money.Format(30) &&
                    Enumerable.Range(1,count-1).All(i=>rows[i].PendingAmountText==Money.Format(2*(11+i))) && proof.Count==count,
                    "Tail lost the prefix, its actual receipt, or its own address");
            }
            Finish(expected,unknown,rejectMiddle);
            Console.WriteLine($"PASS warm КП qty → Materials price: exact pending amounts, FIFO and receipt owner; tickets={count}, failure={unknown}, rejectMiddle={rejectMiddle}, resumed={resume}, mixedAfter={mixedAfter}");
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
