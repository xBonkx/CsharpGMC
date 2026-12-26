using System.Collections.Specialized;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// PERF-063.01. Actual keyboard row menu -> existing scoped block-order
// writer -> actual own toolbar Undo. Exact disposable native fixture only.
internal static class RuntimePositionOrderWpfChecks
{
    internal const string Flag="GMC_INPUT_POSITION_ORDER_WPF_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_PositionOrderProfileNight_20261227",Deployment="82fc44d4c8a14813a4db4f749031f71b";
    private static readonly Guid DatabaseGuid=Guid.Parse("0c34ee24-0e0a-43f3-b0aa-d90ec3cd318d"),Epoch=Guid.Parse("424f8322-3b51-4b3c-b7b3-1c91957eee19");
    private const int Document=30072,SystemId=42949;
    private static readonly long[] Original=[71124,71125,71126,71127],Moved=[71126,71124,71125,71127],Selection=[71124,71125];
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","smr062-night","position-order-profile-stage","native-order.consumed");
    private static DataGrid? watchGrid;
    private static ContextMenu? openedMenu;
    private static int openedCount;
    static RuntimePositionOrderWpfChecks()=>EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
        new RoutedEventHandler((sender,_)=>{if(watchGrid is not null&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,watchGrid)){openedMenu=menu;openedCount++;}}),true);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("REAL_POSITION_ORDER: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&guid==DatabaseGuid&&
            deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath),"exact pristine separately restored fixture; no replay");
    }
    private sealed record Image(SqlWriteFeedCursor Cursor,SqlLinkedFinancialGraph.Snapshot Graph,string Collateral,Dictionary<long,int?> Orders,long Journal);
    private static SqlWriteTarget Target(long id)=>new(SqlWriteEntity.Position,id,"order");
    private static Image Read(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"native epoch or generation changed");
        var graph=SqlLinkedFinancialGraph.Read(conn,tx,Document);
        Need(graph.HasCompleteNativeSnapshot&&!graph.HasOtherContract&&graph.OwnerId==Document,"complete standalone native graph required");
        using var sql=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.locked=0 AND c.company_id IS NULL
                AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_sum IS NULL AND c.smr_mode=N'pos'
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
            SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,p.area_manual,
                (SELECT COUNT_BIG(*) FROM dbo.positions x WHERE x.parent_id=p.id) children,
                (SELECT COUNT_BIG(*) FROM dbo.positions x WHERE x.stage_src=p.id) copies,
                (SELECT COUNT_BIG(*) FROM dbo.procurement x WHERE x.position_id=p.id) procure,
                (SELECT COUNT_BIG(*) FROM dbo.act_lines x WHERE x.position_id=p.id) acts,
                (SELECT COUNT_BIG(*) FROM dbo.shipment_lines x WHERE x.position_id=p.id) issues,
                (SELECT COUNT_BIG(*) FROM dbo.movements x WHERE x.position_id=p.id) moves
            FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND s.id=@system ORDER BY p.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        sql.Parameters.Add("@doc",SqlDbType.BigInt).Value=Document;sql.Parameters.Add("@system",SqlDbType.BigInt).Value=SystemId;
        var orders=new Dictionary<long,int?>();string collateral;long journal;
        using(var r=sql.ExecuteReader())
        {
            collateral=SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                int[] counts=[1,20,47,4];
                for(int set=0;set<counts.Length;set++)
                {
                    int rows=0;writer.Write(r.FieldCount);
                    while(r.Read())
                    {
                        writer.Write(true);rows++;
                        long id=set is 2 or 3?SqlInteger.ReadInt64(r,r.GetOrdinal("id")):0;
                        if(set==2){int ord=r.GetOrdinal("order");orders.Add(id,r.IsDBNull(ord)?null:r.GetInt32(ord));}
                        if(set==3)Need(Original.Contains(id)&&r.GetInt64(1)==SystemId&&r.IsDBNull(2)&&r.IsDBNull(3)&&!r.GetBoolean(4)&&r.IsDBNull(5)&&
                            Enumerable.Range(6,6).All(i=>r.GetInt64(i)==0),"complete plain selected sibling tree changed");
                        for(int i=0;i<r.FieldCount;i++)
                        {
                            string field=r.GetName(i);writer.Write(field);
                            bool movable=set==2&&Original.Contains(id)&&field=="order";
                            writer.Write(movable);if(!movable)SqlNativeValueWitness.WriteEvidence(writer,r,i);
                        }
                    }
                    writer.Write(false);Need(rows==counts[set]&&r.NextResult(),"native owner/system/position membership changed");
                }
            });
            Need(r.Read(),"missing native journal count");journal=r.GetInt64(0);Need(!r.Read()&&!r.NextResult(),"ambiguous native snapshot");
        }
        tx.Commit();return new(cursor,graph,collateral,orders,journal);
    }
    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(connection).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"canonical owned lease required");
        object? State(string n)=>page.GetType().GetField(n,Members)?.GetValue(page)??page.GetType().GetProperty(n,Members)?.GetValue(page);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_serverConflict") is true||State("_saveError") is not null||State("_scopedUnresolved") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string n)=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)State(n)!).ToArray();
        string Status()=> $"unsafe={Unsafe()} pending={State("_scopedWritePending")} writes={State("_pendingWrites")} preview={State("_movePreview") is not null} readback={State("_moveReadbackPending")} saveError={State("_saveError")} conflict={State("_serverConflict")}";
        void Until(Func<bool> done,string reason,int limit=15)
        {
            var clock=Stopwatch.StartNew();Program.PumpUntil(()=>Unsafe()||done()||clock.Elapsed>TimeSpan.FromSeconds(limit),reason);
            Need(!Unsafe()&&done(),reason+" "+Status()+"; no replay");
        }
        var baseline=Read(connection,nonce);var owner=(Guid)State("_scopedSession")!;
        Need(baseline.Journal==0&&baseline.Cursor.Version==0&&Idle()&&!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&
            State("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(baseline.Cursor)&&
            State("_estimate") is EstimateDocument {Locked:false,MoneyFromStages:false,SmrMode:"pos"}&&State("ScopedPositionOrderAdmitted") is true&&
            Original.Select((id,i)=>baseline.Orders[id]==i).All(x=>x),"exact untouched native order owner");
        var source=(EstimateDocument)State("_estimate")!;
        Need(source.ContractId==Document&&source.NativePositionOrders?.Count==47&&source.NativePositionOrders.All(p=>baseline.Orders[p.Key]==p.Value.Order),"exact displayed native order map missing");
        var grid=(DataGrid)page.FindName("EstimateGrid");var window=Window.GetWindow(page)??throw new InvalidOperationException("Missing actual WPF owner");
        var column=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible);
        string[] Label()=>new[]{"TotalText","MaterialsText","VatText"}.Select(n=>((TextBlock)page.FindName(n)).Text).ToArray();
        var labels=Label();
        long[] Order()=>grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsVirtual&&r.Source.SystemId==SystemId).Select(r=>(long)r.Id).ToArray();
        bool SelectionExact()=>grid.SelectedItems.OfType<EditableEstimateRow>().Select(r=>(long)r.Id).ToHashSet().SetEquals(Selection)&&grid.SelectedItems.Count==Selection.Length;
        bool Frame(IReadOnlyList<long> order)=>Order().SequenceEqual(order)&&SelectionExact()&&Label().SequenceEqual(labels);
        bool NativeExact(Image actual,IReadOnlyList<long> order,long journal)
        {
            var expected=new Dictionary<long,int?>(baseline.Orders);
            for(int i=0;i<order.Count;i++)expected[order[i]]=i;
            var graph=baseline.Graph;
            foreach(var id in Original)
                if(graph.Cells.TryGetValue(Target(id),out var before)&&!before.MatchesNative(expected[id]))
                    graph=graph.ProjectCell(new(Target(id),before,SqlWriteValue.From(expected[id])));
            return actual.Journal==journal&&actual.Cursor.Version==journal&&actual.Collateral==baseline.Collateral&&
                actual.Orders.Count==expected.Count&&expected.All(x=>actual.Orders.TryGetValue(x.Key,out var value)&&value==x.Value)&&SqlLinkedFinancialGraph.Same(graph,actual.Graph);
        }
        Need(Order().SequenceEqual(Original)&&source.Totals==((EstimateDocument)State("_estimate")!).Totals,"actual initial sibling order not mounted");
        var rows=Selection.Select(id=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem&&!r.IsSub&&!r.IsVirtual&&!r.IsAreaSummary)).ToArray();
        window.Activate();grid.ScrollIntoView(rows[0],column);grid.UpdateLayout();
        var cell=ScopedEnterHarness.VisibleCell(grid,rows[0],column)??throw new InvalidOperationException("Selected row cell unavailable");
        GridEditingChecks.Click(cell,1);Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,rows[0]),"actual row selection failed");
        grid.SelectedItems.Add(rows[1]);
        Need(SelectionExact()&&ReferenceEquals(grid.CurrentItem,rows[0])&&ContextMenuTarget.KeyboardCell(grid).IsValid,"exact current multi-selected keyboard anchor missing");
        watchGrid=grid;openedMenu=null;openedCount=0;
        MenuItem move;
        try
        {
            var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;
            cell.RaiseEvent(args);Need(args.Handled,"actual keyboard row context route unhandled");
            Until(()=>openedMenu is not null,"actual position row context menu",3);
            Need(openedCount==1&&openedMenu is {IsOpen:true}&&ReferenceEquals(openedMenu.PlacementTarget,grid),"wrong actual row popup");
            move=openedMenu!.Items.OfType<MenuItem>().Single(i=>i.InputGestureText=="Alt+\u2193");
            Need(move.IsEnabled&&SelectionExact(),"actual move-down menu unavailable for two selected roots");
        }
        finally{if(openedMenu is not null)openedMenu.IsOpen=false;watchGrid=null;}
        cell.Focus();Need(SelectionExact()&&ReferenceEquals(grid.CurrentItem,rows[0]),"context close changed selected block");
        // Observe the actual existing collection notifications without replacing
        // a source, intercepting handlers or changing the WPF event order.
        var sourceRef=grid.ItemsSource;var events=sourceRef as INotifyCollectionChanged;
        Need(events is not null,"actual mounted observable order source required");
        var counts=new int[5];
        void CountChange(object? sender,NotifyCollectionChangedEventArgs e)=>counts[(int)e.Action]++;
        void CountReport(string phase)=>Console.WriteLine($"POSITION_ORDER_COLLECTION phase={phase} same_source={ReferenceEquals(sourceRef,grid.ItemsSource)} reset={counts[(int)NotifyCollectionChangedAction.Reset]} add={counts[(int)NotifyCollectionChangedAction.Add]} remove={counts[(int)NotifyCollectionChangedAction.Remove]} move={counts[(int)NotifyCollectionChangedAction.Move]} replace={counts[(int)NotifyCollectionChangedAction.Replace]}");
        events!.CollectionChanged+=CountChange;
        try
        {
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
        {
            var bytes=System.Text.Encoding.UTF8.GetBytes($"{DateTime.UtcNow:O} session={owner:N} system={SystemId} selected=71124,71125");
            marker.Write(bytes);marker.Flush(true);
        }
        using(var holder=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=holder.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("SELECT id FROM dbo.positions WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE id=71124 AND system_id=42949 AND [order]=0;",holder,tx){CommandTimeout=5};
                Need(Convert.ToInt64(hold.ExecuteScalar())==71124L,"cannot hold precise physical order row");
                var gesture=Stopwatch.StartNew();move.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));double returnMs=gesture.Elapsed.TotalMilliseconds;
                double visibleMs=Frame(Moved)?gesture.Elapsed.TotalMilliseconds:double.NaN;
                Until(()=>Frame(Moved),"real selected order visible while SQL held",5);
                if(double.IsNaN(visibleMs))visibleMs=gesture.Elapsed.TotalMilliseconds;
                using var inspect=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id=@@SPID AND session_id<>@@SPID;",holder,tx){CommandTimeout=2};
                bool blocked=false;
                Until(()=>{if(!blocked)blocked=(long)inspect.ExecuteScalar()!>0;return blocked&&State("_scopedQueue") is ContractCellSaveQueue {PendingCount:>0};},"actual native order SQL blocked",5);
                Need(State("_movePreview") is EstimateDocument preview&&preview.Totals==source.Totals&&State("_moveReadbackPending") is true&&
                    History("_scopedUndo").Length==0&&Frame(Moved)&&NativeExact(Read(connection,nonce),Original,0),"pre-ACK exact visible block/selection/totals and untouched native order required");
                Console.WriteLine($"POSITION_ORDER_PREACK selected=71124,71125 moved=71126,71124,71125,71127 return_ms={returnMs:F2} visible_ms={visibleMs:F2} native_blocked={blocked} selection_retained=True totals_unchanged=True journal=0");
                CountReport("forward-held");
            }
            finally{tx.Rollback();}
        }
        Until(()=>Idle()&&History("_scopedUndo").Length==1,"native block order confirmed");
        var saved=History("_scopedUndo").Single();
        void Confirm((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) saved,IReadOnlyList<long> before,IReadOnlyList<long> after)
        {
            var cmd=saved.Command;var receipt=saved.Result.Receipt;
            Need(cmd.Adapter is SqlPositionOrderCommand&&cmd.Intent.AtomicGroupId is not null&&cmd.Intent.Changes.Count==4&&
                SqlWriteReceipt.IsConfirmed(owner,cmd.Intent,saved.Result)&&receipt is not null&&
                receipt.Changes.Select(c=>c.Target.Id).ToHashSet().SetEquals(Original)&&receipt.Changes.All(c=>c.Target==Target(c.Target.Id)&&
                    c.Before.MatchesNative(Array.IndexOf(before.ToArray(),c.Target.Id))&&c.After.MatchesNative(Array.IndexOf(after.ToArray(),c.Target.Id))),"exact owned native order-only receipt differs");
            var reconciled=SqlWriteExecutor.ReconcileOwnedSchema32(connection,nonce,cmd.Intent);
            Need(SqlWriteReceipt.IsConfirmed(owner,cmd.Intent,reconciled)&&reconciled.Receipt!.Changes.SequenceEqual(receipt!.Changes),"exact durable order receipt missing");
        }
        Confirm(saved,Original,Moved);
        var terminal=Read(connection,nonce);
        Need(NativeExact(terminal,Moved,1)&&Frame(Moved)&&State("_estimate") is EstimateDocument published&&published.Totals==source.Totals,"terminal order or native collateral changed");
        CountReport("forward-settled");
        var undo=(Button)page.FindName("UndoButton");Need(undo.IsEnabled,"real own order Undo unavailable");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Until(()=>Idle()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==1,"actual own toolbar order Undo");
        Confirm(History("_scopedRedo").Single(),Moved,Original);
        var restored=Read(connection,nonce);
        Need(NativeExact(restored,Original,2)&&Frame(Original)&&State("_estimate") is EstimateDocument original&&original.Totals==source.Totals,"full raw order/native graph/visible selection restore missing");
        CountReport("inverse-settled");
        Console.WriteLine($"PASS REAL_POSITION_ORDER forward=1 own_undo=1 physical_order_fields=4+4 full_graph={baseline.Graph.Cells.Count} rows={baseline.Orders.Count} collateral_exact=True selection_retained=True restored=True journal=2");return 0;
        }
        finally{events.CollectionChanged-=CountChange;}
    }
}
