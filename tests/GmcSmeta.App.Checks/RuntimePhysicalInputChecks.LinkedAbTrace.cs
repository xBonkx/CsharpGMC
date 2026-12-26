using System.Data;
using System.Diagnostics;
using System.Globalization;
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

internal static partial class RuntimePhysicalInputChecks
{
    // One copied-root A and one separately reviewed physically disjoint
    // copied-root B. The real seed has no eligible no-copy B. This is a
    // diagnostic of editor admission, not a proof of disjoint write scopes.
    private const long AbPeer=4489,AbPeerCopy=7849;
    private const int AbSystem=591,AbPeerSystem=590;
    private sealed record AbNative(long Root,long Copy,long System,long CopySystem,
        SqlWriteValue Quantity,SqlWriteValue CopyQuantity,SqlWriteValue Price,SqlWriteValue CopyPrice,
        SqlWriteValue Formulas,SqlWriteValue CopyFormulas);
    private sealed record AbSnapshot(SqlWriteFeedCursor Cursor,AbNative A,AbNative B,long Journal);

    private static AbSnapshot ReadAbNative(string connection,string nonce,LinkedTraceRequest request)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        TraceNeed(cursor.ProtocolEpoch==request.ExpectedEpoch&&!cursor.IsPartial,"ab_native_epoch");
        using var q=new SqlCommand("""
            SELECT p.id,c.id,p.system_id,c.system_id,p.qty,c.qty,p.price,c.price,p.formulas,c.formulas
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts owner ON owner.id=sy.contract_id
            JOIN dbo.positions c ON c.stage_src=p.id JOIN dbo.systems cs ON cs.id=c.system_id JOIN dbo.contracts st ON st.id=cs.contract_id
            WHERE sy.contract_id=13 AND ((p.id=@a AND c.id=@ac) OR (p.id=@b AND c.id=@bc))
              AND owner.kind=N'kp' AND owner.company_id=2 AND owner.locked=0 AND owner.stage_of IS NULL
              AND owner.agreement_id IS NULL AND owner.base_contract_id IS NULL
              AND st.id=17 AND st.stage_of=13 AND st.stage_rest=1 AND st.locked=0
              AND p.parent_id IS NULL AND p.stage_src IS NULL AND c.parent_id IS NULL
              AND p.out_of_kp=0 AND c.out_of_kp=0 AND p.area_manual IS NULL AND c.area_manual IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.positions other WHERE other.stage_src=p.id AND other.id<>c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id IN(p.id,c.id))
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id IN(p.id,c.id))
              AND NOT EXISTS(SELECT 1 FROM dbo.procurement a WHERE a.position_id IN(p.id,c.id))
              AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines a WHERE a.position_id IN(p.id,c.id))
              AND NOT EXISTS(SELECT 1 FROM dbo.movements a WHERE a.position_id IN(p.id,c.id))
            ORDER BY p.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx){CommandTimeout=5};
        q.Parameters.Add("@a",SqlDbType.BigInt).Value=request.Root;q.Parameters.Add("@ac",SqlDbType.BigInt).Value=request.Copy;
        q.Parameters.Add("@b",SqlDbType.BigInt).Value=AbPeer;q.Parameters.Add("@bc",SqlDbType.BigInt).Value=AbPeerCopy;
        var rows=new Dictionary<long,AbNative>();
        using(var r=q.ExecuteReader())
        {
            SqlWriteValue V(int i)=>SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i));
            while(r.Read())
            {
                var root=Convert.ToInt64(r.GetValue(0));
                rows.Add(root,new(root,Convert.ToInt64(r.GetValue(1)),Convert.ToInt64(r.GetValue(2)),Convert.ToInt64(r.GetValue(3)),
                    V(4),V(5),V(6),V(7),V(8),V(9)));
            }
            TraceNeed(rows.Count==2&&rows.ContainsKey(request.Root)&&rows.ContainsKey(AbPeer)&&
                r.NextResult()&&r.Read(),"ab_exact_native_pair");
            var count=r.GetInt64(0);TraceNeed(!r.Read()&&!r.NextResult(),"ab_exact_journal_floor");
            r.Close();tx.Commit();return new(cursor,rows[request.Root],rows[AbPeer],count);
        }
    }

    private static int RunLinkedAbTrace(EstimateView page,string connection,string nonce,LinkedTraceRequest request)
    {
        object? S(string key)=>Member(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_scopedUnresolved") is not null||S("_saveError") is not null||S("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)S("_scopedUndo")!).ToArray();
        TraceNeed(request.Ab&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&S("_scopedSession") is Guid session0&&session0!=Guid.Empty&&
            S("_estimate") is EstimateDocument {ContractId:13,Locked:false,MoneyFromStages:true}&&Equals(S("_visibleEstimateMode"),"estimate"),"ab_mounted_owner");
        var session=(Guid)S("_scopedSession")!;
        Program.PumpUntil(()=>Idle()||Unsafe(),"fresh linked A/B owner");
        var before=ReadAbNative(connection,nonce,request);
        var owner=ReadLinkedTraceSnapshot(connection,nonce,request,session);
        bool NoFormula(SqlWriteValue v)=>SqlFormulaKeyEvidence.Read(v,"qty").Value is null;
        TraceNeed(before.Journal==0&&before.A.Root==request.Root&&before.A.Copy==request.Copy&&before.A.System==AbSystem&&
            before.A.Quantity.MatchesNative(1d)&&before.A.CopyQuantity.MatchesNative(1d)&&before.A.Price.MatchesNative(1325d)&&before.A.CopyPrice.MatchesNative(1325d)&&
            before.B.Root==AbPeer&&before.B.Copy==AbPeerCopy&&before.B.System==AbPeerSystem&&
            before.B.Quantity.MatchesNative(2d)&&before.B.CopyQuantity.MatchesNative(2d)&&before.B.Price.MatchesNative(533d)&&before.B.CopyPrice.MatchesNative(533d)&&
            NoFormula(before.A.Formulas)&&NoFormula(before.A.CopyFormulas)&&NoFormula(before.B.Formulas)&&NoFormula(before.B.CopyFormulas)&&
            before.Cursor.IsSameCompletedCheckpoint(owner.Cursor),"ab_reviewed_native_values");
        var tree=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=S("_scopedCursor") as SqlWriteFeedCursor;
        var grid=(DataGrid)page.FindName("EstimateGrid");var col=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var a=grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==request.Root);
        var b=grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==AbPeer);
        var gate=typeof(EstimateView).GetMethod("CanEditIdentityCell",BindingFlags.Instance|BindingFlags.NonPublic);
        bool IdleOffer(EditableEstimateRow row,AbNative exact)=>tree is not null&&tree.Supports(row.Id,"qty")&&
            tree.Rows.TryGetValue(row.Id,out var native)&&native.Quantity.Equals(exact.Quantity)&&native.Formulas.Equals(exact.Formulas)&&
            native.System==exact.System&&row.Source.SystemId==exact.System&&row.Source.Qty==Money.FromDouble((double)exact.Quantity.Value!)&&
            gate?.Invoke(page,[row,"qty"]) is true; // read-only exact idle guard, not editor/writer invocation
        TraceNeed(!Unsafe()&&Idle()&&History().Length==0&&owner.JournalRows==0&&floor is not null&&floor.IsSameCompletedCheckpoint(before.Cursor)&&
            ReferenceEquals(S("_scopedIdentityCursor"),floor)&&tree?.Owner is {ContractId:13,StageOf:null,Locked:false,Kind:"kp"}&&tree.Nonce==nonce&&
            IdleOffer(a,before.A)&&IdleOffer(b,before.B)&&!GridEditInteraction.HasPendingEdit(grid),"ab_both_actual_idle_offers");
        Window.GetWindow(page)?.Activate();
        StartupTrace.Sample("linked_first_input_preflight");
        var metrics=Directory.EnumerateFiles(request.TraceDir,$"performance-{Environment.ProcessId}-*.csv").SingleOrDefault(f=>
            TraceLines(f).Any(l=>l.Contains(",linked_first_input_preflight,",StringComparison.Ordinal)));
        TraceNeed(metrics is not null,"ab_phase_trace_writable");
        var sample=new Sample(new Slot(1,"qty",request.Root,true)){Input=request.After.ToString(CultureInfo.InvariantCulture)};
        request.Consume(session); // no reuse of A, even refusal/error/unknown
        bool entered=false,immediate=false,peerProof=false,opened=false,refused=false,selected=false,handled=false,clean=false;
        int peerCommits=0;double peerMs=0;
        try
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var hold=conn.BeginTransaction(IsolationLevel.Serializable);
            try
            {
                using var holdRoot=new SqlCommand("""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK)
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@root AND sy.contract_id=13 AND p.qty=@before
                    AND EXISTS(SELECT 1 FROM dbo.positions c WHERE c.stage_src=p.id AND c.id=@copy);
                    """,conn,hold){CommandTimeout=5};
                holdRoot.Parameters.Add("@root",SqlDbType.BigInt).Value=request.Root;
                holdRoot.Parameters.Add("@copy",SqlDbType.BigInt).Value=request.Copy;
                holdRoot.Parameters.Add("@before",SqlDbType.Float).Value=(double)request.Before;
                TraceNeed(Convert.ToInt64(holdRoot.ExecuteScalar())==request.Root,"ab_test_hold_exact_root");
                immediate=Gesture(grid,a,col,sample,()=>{},enterStarting:()=>entered=true);
                if(entered&&immediate)
                {
                    var clock=Stopwatch.StartNew();
                    var cell=ScopedEnterHarness.VisibleCell(grid,b,col);
                    if(cell is null){grid.ScrollIntoView(b,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,b,col);}
                    TraceNeed(cell is not null,"ab_actual_peer_cell");
                    void End(object? _,DataGridCellEditEndingEventArgs e)
                    {if(ReferenceEquals(e.Row.Item,b)&&e.EditAction==DataGridEditAction.Commit)peerCommits++;}
                    grid.CellEditEnding+=End;
                    try
                    {
                        GridEditingChecks.Click(cell!,1);
                        selected=ReferenceEquals(grid.CurrentCell.Item,b)&&ReferenceEquals(grid.CurrentCell.Column,col)&&
                            cell!.IsKeyboardFocusWithin&&!cell.IsEditing;
                        var typed=GridEditingChecks.TypeAtCell(cell!,"3");handled=typed.Handled;
                        var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                        opened=selected&&handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text=="3";
                        refused=selected&&editor is null&&!cell!.IsEditing;
                        peerMs=clock.Elapsed.TotalMilliseconds;
                        Console.WriteLine($"LINKED_AB_FIRST_SYMBOL peer={AbPeer} idle_offer=true selected={selected} handled={handled} opened={opened} refused={refused} editor_ms={peerMs:F2} scoped_write_pending={S("_scopedWritePending")} burst={S("_scopedCellBurst") is not null} unsettled={page.HasUnsettledCacheWrites}");
                    }
                    finally
                    {
                        // B is never submitted. Cancel only an unexpectedly
                        // opened B draft, not A's immutable accepted operation.
                        if(ReferenceEquals(grid.CurrentCell.Item,b)&&cell!.IsEditing)
                        {
                            grid.CancelEdit(DataGridEditingUnit.Cell);
                            grid.CancelEdit(DataGridEditingUnit.Row);
                        }
                        clean=!cell!.IsEditing&&(!ReferenceEquals(grid.CurrentCell.Item,b)||GridEditInteraction.EditingCellContent(grid) is null);
                        grid.CellEditEnding-=End;
                    }
                    var held=ReadAbNative(connection,nonce,request);
                    peerProof=(opened||refused)&&clean&&peerCommits==0&&held.Journal==0&&History().Length==0&&
                        held.A==before.A&&held.B==before.B&&held.Cursor.IsSameCompletedCheckpoint(before.Cursor);
                    Console.WriteLine($"LINKED_AB_HELD peer={AbPeer} accepted_symbol={opened} refused_symbol={refused} peer_commit_events={peerCommits} clean={clean} journal0={held.Journal==0} native_unchanged={held.A==before.A&&held.B==before.B} exact_held={peerProof}");
                }
            }
            finally{hold.Rollback();}
        }
        catch(Exception ex){Console.Error.WriteLine("LINKED_AB gesture_error="+ex.GetType().Name+" no_replay=true");}
        Console.WriteLine($"LINKED_AB_A root={request.Root} first_symbol={sample.Ready} enter={entered} commit_events={sample.CommitEvents} immediate={immediate} enter_ms={sample.EnterMs:F1} reason={sample.Reason}");
        var wait=Stopwatch.StartNew();
        if(entered)Program.PumpUntil(()=>Unsafe()||Idle()&&History().Length>0||wait.Elapsed>=TimeSpan.FromSeconds(30),"bounded single A after hold release");
        var history=History();var own=history.Length==1?history[0]:default;
        bool confirmed=own.Command is not null&&own.Command.Adapter is SqlEstimateIdentityCommand&&!own.Result.AlreadyRecorded&&
            SqlWriteReceipt.IsConfirmed(session,own.Command.Intent,own.Result)&&own.Command.Intent.Changes.Any(d=>
                d.Target==new SqlWriteTarget(SqlWriteEntity.Position,request.Root,"qty")&&d.Expected.MatchesNative(1d)&&d.Desired.MatchesNative(2d));
        var end=ReadLinkedTraceSnapshot(connection,nonce,request,session,confirmed?own.Command:null,confirmed?own.Result!.Receipt:null);
        var terminal=ReadAbNative(connection,nonce,request);
        var events=TraceLines(metrics!).SkipWhile(l=>!l.Contains(",linked_first_input_preflight,",StringComparison.Ordinal))
            .Skip(1).Select(l=>l.Split(',')).Where(parts=>parts.Length>=7&&parts[3].StartsWith("identity_qty_",StringComparison.Ordinal)).ToArray();
        bool correlated=events.Length>0&&events.Select(p=>p[2]).Distinct().Count()==1&&long.TryParse(events[0][2],out var seq)&&seq>0;
        if(correlated)foreach(var e in events)Console.WriteLine($"LINKED_FIRST_PHASE op={e[2]} phase={e[3]} ticks={e[4]} frequency={e[5]} duration_ms={e[6]}");
        bool uiNew=grid.Items.OfType<EditableEstimateRow>().SingleOrDefault(r=>PhysicalId(r)==request.Root) is {} published&&
            MatchesText("qty",Displayed(published,"qty"),sample.Input);
        bool pass=entered&&immediate&&peerProof&&Idle()&&!Unsafe()&&confirmed&&end.ReceiptExact&&terminal.Journal==1&&
            terminal.Cursor.IsSameCompletedCheckpoint(end.Cursor)&&terminal.A.Quantity.MatchesNative(2d)&&terminal.B==before.B&&uiNew&&correlated;
        Console.WriteLine($"LINKED_AB_TERMINAL peer={AbPeer} peer_native_unchanged={terminal.B==before.B} a_copy_qty={terminal.A.CopyQuantity.Value} a_journal={terminal.Journal} exact_receipt={end.ReceiptExact} settled={Idle()} unsafe={Unsafe()} wait_ms={wait.Elapsed.TotalMilliseconds:F1} pass={pass} no_retry=true");
        return pass?0:1;
    }
}
