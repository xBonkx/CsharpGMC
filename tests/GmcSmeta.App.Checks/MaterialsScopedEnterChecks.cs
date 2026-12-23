using System.Data;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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
        const int contract=41, obj=14, system=7;
        var roots=Enumerable.Range(1,4).Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),"Материал "+id,"шт",2,10,20,3,false,""){ SystemId=system }).ToArray();
        var doc=new EstimateDocument(contract,"КП","КП","","","",0,false,false,"",1,4,roots,roots,
            new(contract,"kp","",0,80,0,80,80,0,4)){RoundRows=true,SmrMode="sum",Statistics=new(80,0,0)};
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
            foreach(var (f,v) in new[]{("qty",2d),("price",10d),("purchase_price",3d)})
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
