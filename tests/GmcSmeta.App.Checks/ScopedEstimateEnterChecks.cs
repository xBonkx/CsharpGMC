using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class ScopedEstimateEnterChecks
{
    internal static void CheckWaitingInput() => Scenario(false,"price",waitingText:true);

    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_TAB_DRAFT_CHECK") == "1")
        {
            Scenario(holdRead:false,nextField:"price",discardDraft:true);
            return;
        }
        Scenario(holdRead:false,nextField:"price"); // Enter A while SQL cannot complete; then admit B.
        Scenario(holdRead:true,nextField:"qty");
        Scenario(holdRead:true,nextField:"price");
        Scenario(holdRead:false,nextField:"price",unknownB:true);
        Scenario(holdRead:false,nextField:"price",discardDraft:true);
        Scenario(holdRead:false,nextField:"price",expiryProbe:true);
        Scenario(holdRead:true,nextField:"qty",expiryPending:true);
    }

    private static void Scenario(bool holdRead,string nextField,bool unknownB=false,bool discardDraft=false,bool expiryProbe=false,bool expiryPending=false,bool waitingText=false)
    {
        var heading=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,40,null,false,""){SystemId=8};
        EstimateRow Root(int id,int sort) => new EstimateRow(RowKind.Position,1,sort,id,false,sort.ToString(),
            "Узел "+id,"шт",2,10,20,null,false,""){SystemId=8};
        var a=Root(31,1);var b=Root(42,2);
        var original=new EstimateDocument(12,"КП","КП","","","",0m,true,false,"",1,2,[heading,a,b],[a,b],
            new(12,"kp","",0,40,0,40,40,0,2)){RoundRows=true,SmrMode="pos",Statistics=new(40,0,0),
            NativeSectionOrders=new Dictionary<int,int?>{[8]=0},NativeSectionSources=new Dictionary<int,long?>{[8]=null},
            NativePositionOrders=new Dictionary<int,(int,int?,int?,long?,bool?)>{[31]=(8,null,0,null,false),[42]=(8,null,1,null,false)}};
        using var h=new ScopedEnterHarness(original);
        var owner=new SqlSectionIdentity(12,14,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var nums=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var row in new[]{a,b})
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("work_price",null),("area_manual",null)})
                nums[(row.Id,f)]=ScopedEnterHarness.Number(h.Cursor,12,14,row,f,v);
        var type=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,
            [new Dictionary<long,SqlNoteWriteBaseline>(),nums,new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        var identities=new SqlEstimateIdentityOriginal(h.Nonce,owner,new[]{a,b}.Select(r=>
            new SqlEstimateIdentityOriginal.Row(r.Id,8,null,null,false,V(r.Name),V(r.Unit),V((long)r.Id+100),V(2d),V(null),V(null),V(null))))
            {EstimateCells=true};
        h.Set("_scopedEstimateIdentity",identities);h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedStructureIdentity",owner);
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        var rows=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem).ToArray();
        DataGridColumn Col(string f)=>grid.Columns.Single(c=>c.SortMemberPath==f);
        TextBox? Begin(int i,string f)=>ScopedEnterHarness.Begin(grid,rows[i],Col(f));
        h.Window.Activate();
        if(waitingText) { h.CheckWaitingInput(grid,rows[1],Col("price")); return; }
        void Expire(SqlWriteFeedCursor floor,SqlWriteFeedCursor current,long minimum) => typeof(EstimateView)
            .GetMethod("RequestExpiredParentReadback",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(h.Page,[floor,current,minimum]);
        SqlWriteFeedCursor Current() => new(h.Cursor.ProtocolEpoch,h.Cursor.Version+3,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId);
        var timer=(EstimateRefreshScheduler)h.Get("_reloadTimer")!;
        if(expiryProbe)
        {
            timer.Stop();var current=Current();var revision=h.Get("_publishedEstimateRevision");
            // Same numeric value does not make an obsolete publication the current owner.
            var retired=new SqlWriteFeedCursor(h.Cursor.ProtocolEpoch,h.Cursor.Version,h.Cursor.TrackingStartVersion,h.Cursor.JournalTableObjectId);
            Expire(retired,current,h.Cursor.Version+1);Expire(h.Cursor,current,h.Cursor.Version);
            if(timer.IsEnabled || !Equals(revision,h.Get("_publishedEstimateRevision")))throw new Exception("Nonexpired or retired publication revoked the current editor");
            var draft=Begin(0,"qty")??throw new Exception("Expected real editable draft before expired feed hint");draft.Text="123";
            Expire(h.Cursor,current,h.Cursor.Version+1);
            if(!timer.IsEnabled || draft.Text!="123" || !Equals(revision,h.Get("_publishedEstimateRevision")) || h.Submitted.Length!=0)
                throw new Exception("History expiry lost unsubmitted draft instead of deferring fresh read");
            timer.Stop();grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
            Expire(h.Cursor,current,h.Cursor.Version+1);
            if(!timer.IsEnabled || !Equals(h.Get("_publishedEstimateRevision"),"") || !ReferenceEquals(h.Get("_scopedCursor"),h.Cursor) ||
                !ReferenceEquals(h.Get("_scopedFeedCursor"),current) || h.Submitted.Length!=0 || h.Get("_serverConflict") is true)
                throw new Exception("History expiry did not schedule an authoritative refresh under the exact forward floor");
            timer.Stop(); // this offline check never starts a SQL read
            return;
        }
        var input=Begin(0,"qty")??throw new Exception("Eligible initial ordinary КП editor is unavailable");
        input.Text="3";
        ScopedEnterHarness.Enter(grid);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"Enter A accepted by held ordinary queue");
        if(rows[0].DisplayAmount!=30m) throw new Exception("A line price should already show 3 × 10");
        ScopedEnterHarness.Wait(()=>((TextBlock)h.Page.FindName("MaterialsText")).Text==EstimateVisualPolicy.AmountText(50m),
            "КП visible materials total before SQL ACK");
        CancellationTokenSource? read=null;
        if(holdRead)
        {
            h.AckNext();
            read=h.HoldConfirmedReadback();
        }
        // Trying a real but conflicting editor must leave the held native reader alone.
        if(Begin(0,"name") is not null || read?.IsCancellationRequested==true) throw new Exception("Identity overlap stole predecessor");
        if(holdRead && (Begin(1,"name") is not null || read!.IsCancellationRequested))
            throw new Exception("Contract membership conflict must not steal an active read");
        h.Set("_serverConflict",true);
        if(Begin(1,nextField) is not null || read?.IsCancellationRequested==true) throw new Exception("Conflicting page admits edit");
        h.Set("_serverConflict",false);
        h.Set("_estimate",original with {Locked=true});
        if(Begin(1,nextField) is not null || read?.IsCancellationRequested==true) throw new Exception("Signed page admits edit");
        h.Set("_estimate",original);
        var next=Begin(1,nextField)??throw new Exception("Independent КП "+nextField+" waits for "+(holdRead?"readback":"SQL"));
        if(read is not null) h.FinishObsoleteRead(read);
        if(discardDraft)
        {
            next.Text="незавершённое";
            h.DiscardGridDraftAndSwitch(grid,"SummaryModeTab","summary",()=>rows[0].DisplayAmount==30m && rows[1].DisplayAmount==20m,preview:true);
            return;
        }
        next.Text=nextField=="qty"?"4":nextField=="price"?"11":"Затвор";
        ScopedEnterHarness.Enter(grid);
        if(!holdRead)
        {
            if(h.Submitted.Length!=1 || rows[1].DisplayAmount!=22m)
                throw new Exception("Second input did not paint before first SQL completed");
            h.AckNext();
        }
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"ordered durable admission of actual next editor");
        if(!h.Submitted[1].Intent.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==b.Id && c.Target.Field==nextField))
            throw new Exception("Second editor wrote a different cell");
        if(unknownB)
        {
            h.RejectNext(unknown:true);
            ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"uncertain terminal collection");
            if(h.Submitted.Length!=2 || h.Get("_serverConflict") is not true) throw new Exception("Unknown result retried or accepted");
        }
        else
        {
            h.AckNext();
            var terminalRead=h.HoldConfirmedReadback();
            if(h.Get("_scopedCellReadbacks") is not System.Collections.IDictionary proofs || proofs.Count!=2 ||
                h.Get("_saveAwaitingReadback") is not true || h.Submitted[0].Intent.OperationId==h.Submitted[1].Intent.OperationId)
                throw new Exception("Second edit lost either independent receipt or required reconciliation");
            if(expiryPending)
            {
                var burst=h.Get("_scopedCellBurst");var observed=h.Get("_scopedFeedCursor");
                Expire(h.Cursor,Current(),h.Cursor.Version+1);
                if(!timer.IsEnabled || terminalRead.IsCancellationRequested || !ReferenceEquals(burst,h.Get("_scopedCellBurst")) ||
                    !ReferenceEquals(observed,h.Get("_scopedFeedCursor")) || proofs.Count!=2 || h.Submitted.Length!=2)
                    throw new Exception("History expiry stole the active own-receipt read or repeated SQL");
                timer.Stop();
            }
        }
    }
}
