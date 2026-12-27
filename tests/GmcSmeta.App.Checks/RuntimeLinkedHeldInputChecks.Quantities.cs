using System.Data;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeLinkedHeldInputChecks
{
    private const string RestWpfDatabase="GmcSmetaPilot_Test_Dot_LinkedRestWpfProofNight_20261227",RestWpfDeployment="415eacf7611e48feb504a40ef5815257";
    private static readonly Guid RestWpfGuid=Guid.Parse("a357b0c7-72c2-45a9-bac6-63315d0ada88"), RestWpfEpoch=Guid.Parse("49003a30-71c6-427f-a302-f3f1d9fe84f3");
    private const string RestDirectDatabase="GmcSmetaPilot_Test_Dot_LinkedRestDirectNight_20261227",RestDirectDeployment="4d9f6aa4aa934d6c927e8e2076a23952";
    private static readonly Guid RestDirectGuid=Guid.Parse("ce6b9174-3883-483b-b443-b884a688811c"),RestDirectEpoch=Guid.Parse("4c4614de-4588-4225-8d7b-27a133949827");
    private const string RestOpenDirectDatabase="GmcSmetaPilot_Test_Dot_LinkedRestOpenDirectNight_20261227",RestOpenDirectDeployment="b2a0ecfcc5fd4c72a04423cfcf0af070";
    private static readonly Guid RestOpenDirectGuid=Guid.Parse("0ff59d6b-1a69-4087-bf45-88861d6a3394"),RestOpenDirectEpoch=Guid.Parse("73cc54d9-a1df-4c0e-92ec-c32599c2d525");
    private static readonly (long Root,long Copy,double Quantity,double Price)[] RestWpfPairs=[(4496,7852,1d,1325d),(4489,7849,2d,533d)];

    internal static void RequireRestCopyTarget(string catalog,Guid guid,string? deployment,Guid epoch,int document,bool direct)
    {
        bool original=catalog==(direct?RestDirectDatabase:RestWpfDatabase)&&guid==(direct?RestDirectGuid:RestWpfGuid)&&
            deployment==(direct?RestDirectDeployment:RestWpfDeployment)&&epoch==(direct?RestDirectEpoch:RestWpfEpoch);
        bool openDirect=direct&&catalog==RestOpenDirectDatabase&&guid==RestOpenDirectGuid&&
            deployment==RestOpenDirectDeployment&&epoch==RestOpenDirectEpoch;
        Need(document==Document&&(original||openDirect),"linked copied quantity requires its exact fresh disposable target");
    }

    internal static int RunQuantities(EstimateView page,string connection,string nonce,int document,bool restCopy=false,bool direct=false,OwnedMixedLinkedQuantityChecks.Target? mixed=null)
    {
        Need(!direct||restCopy,"direct mode is only for the exact copied-root scenario");
        var catalog=new SqlConnectionStringBuilder(connection).InitialCatalog;
        bool openDirect=direct&&catalog==RestOpenDirectDatabase;
        var expectedEpoch=mixed?.Epoch??(direct?(openDirect?RestOpenDirectEpoch:RestDirectEpoch):restCopy?RestWpfEpoch:Epoch);
        bool hasGuid=Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid);
        var deployment=Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT");
        if(mixed is null)
        {
            Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
                Environment.GetEnvironmentVariable(direct?"GMC_INPUT_LINKED_REST_COPY_DIRECT_ONLY":restCopy?"GMC_INPUT_LINKED_REST_COPY_HELD_ONLY":"GMC_INPUT_LINKED_QTY_HELD_ONLY")=="1" && document==Document &&
                hasGuid&&Environment.GetEnvironmentVariable("GMC_COST_EPOCH")==expectedEpoch.ToString("D") &&
                SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only the pinned, separately restored test database");
            if(restCopy)RequireRestCopyTarget(catalog,guid,deployment,expectedEpoch,document,direct);
            else Need(catalog==Database&&guid==DatabaseGuid&&deployment==Deployment,"original no-copy fixture identity");
        }
        else
        {
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection,nonce);
            Need(direct&&restCopy&&!openDirect&&document==mixed.Document&&catalog=="GmcSmetaPilot_SqlConcur_"+nonce[..12]&&
                expectedEpoch!=Guid.Empty,"only the separately verified fresh owned mixed manifest");
        }
        NativeImage Load()=>Read(connection,nonce,expectedEpoch,mixed?.RestStage??(restCopy?17:Stage),document);
        object? S(string name)=>Get(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Failed()=>S("_serverConflict") is true || S("_saveError") is not null || S("_scopedUnresolved") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Until(Func<bool> done,string name){Program.PumpUntil(()=>done()||Failed(),name);Need(!Failed(),name+" conflict/unknown; do not retry");}
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;Until(Idle,"real linked KP ready");
        var before=Load();var basis=S("_scopedEstimateFinancial");
        var graph=Get(basis,"Original") as SqlFinancialGraphOriginal;var series=Get(basis,"LinkedQuantities") as SqlEstimateIdentityCommand.LinkedQuantitySeries;
        var tree=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;var shown=S("_estimate") as EstimateDocument;
        var cursor=S("_scopedCursor") as SqlWriteFeedCursor;var session=(Guid)S("_scopedSession")!;
        Need(series is not null && graph is not null && tree is not null && shown is {MoneyFromStages:true} &&
            cursor is not null && cursor.IsSameCompletedCheckpoint(before.Cursor) && ReferenceEquals(Get(basis,"Cursor"),cursor) &&
            SqlLinkedFinancialGraph.Same(graph.Graph,before.Graph) && History().Length==0 && (!restCopy||before.Journal==0&&series.HasRestCopies),"no verified independent roots on exact native snapshot");
        var grid=(DataGrid)page.FindName("EstimateGrid");var col=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&!c.IsReadOnly&&c.Visibility==Visibility.Visible);
        var ready=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsVirtual&&!r.IsSub&&!r.IsGroup && r.Source.Price>0 &&
            series!.CanReserve(tree!,graph!,shown!,cursor!,r.Source)).ToArray();
        var candidates=mixed is not null?new[]{mixed.CopiedRoot,mixed.PlainRoot}.Select(id=>ready.SingleOrDefault(r=>r.Id==id)).OfType<EditableEstimateRow>().ToArray():
            restCopy?RestWpfPairs.Select(p=>ready.SingleOrDefault(r=>r.Id==p.Root)).OfType<EditableEstimateRow>().ToArray():ready.Take(2).ToArray();
        if(mixed is not null)Console.WriteLine($"MIXED_LINKED_QTY_OPEN parent={document} copied={mixed.CopiedRoot} copy={mixed.RestCopy} plain={mixed.PlainRoot} eligible={ready.Length} matched={candidates.Length}");
        Need(candidates.Length==2&&candidates.All(r=>r.Id is not (4485 or 4486)),"requires two exact approved independent roots; no fixture seeding");
        if(mixed is not null)
        {
            Need(tree!.Owner.ContractId==mixed.Document && graph!.Identity==tree.Owner&&graph.FixtureNonce==nonce&&
                before.Parent.Positions==2500&&before.Graph.HasCompleteNativeSnapshot&&History(false).Length==0&&
                series!.HasRestCopy(mixed.CopiedRoot)&&!series.HasRestCopy(mixed.PlainRoot)&&
                before.Graph.LinkedTopology(default).Incoming(mixed.CopiedRoot).SequenceEqual(new long[]{mixed.RestCopy})&&
                before.Graph.LinkedTopology(default).Incoming(mixed.PlainRoot).Count==0,
                "same complete native opening must authorize the actual copied AND uncopied root");
        }
        else if(restCopy)
        {
            bool Raw(long id,string field,object value)=>before.Graph.Cells.TryGetValue(P(id,field),out var raw)&&raw.MatchesNative(value);
            Need(RestWpfPairs.All(p=>Raw(p.Root,"qty",p.Quantity)&&Raw(p.Copy,"qty",p.Quantity)&&Raw(p.Root,"price",p.Price)&&
                Raw(p.Copy,"price",p.Price)&&Raw(p.Copy,"stage_src",p.Root)),"fresh copied roots differ from reviewed native image");
            if(openDirect)Need(ready.Length==306&&before.Graph.Cells.Count==79255,"exact copied opening cohort or graph changed; do not edit");
            Console.WriteLine($"LINKED_COPY_OPEN native_candidates={ready.Length} graph_cells={before.Graph.Cells.Count} roots={string.Join(",",candidates.Select(r=>r.Id))} journal={before.Journal}");
        }
        var expected=new List<SqlWriteChange>();
        foreach(var r in candidates)
        {
            string input=(r.Source.Qty+1m).ToString("0.################",CultureInfo.InvariantCulture);
            Need(series!.TryLiteral(tree!,graph!,shown!,cursor!,r.Source,input,out var delta),"candidate literal refused");
            expected.Add(delta!);
        }
        Exception? gestures=null;bool groupsAndFooter=false,held=false,addresses=false;
        var seen=new HashSet<Guid>();
        if(restCopy&&mixed is null)
        {
            var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225","smr062-night",direct?(openDirect?"linked-rest-open-direct-stage":"linked-rest-direct-stage"):"linked-rest-wpf-proof-stage");
            var marker=Path.Combine(directory,$"{guid:N}-{expectedEpoch:N}-{Document}-copy-wpf.consumed");
            using var stream=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            stream.Write(System.Text.Encoding.UTF8.GetBytes($"{DateTime.UtcNow:O} session={session:D} roots=4496,4489 copies=7852,7849"));stream.Flush(true);
        }
        EstimateDocument? heldProjection=null;
        int[] affectedSections=[];
        var frame=Stopwatch.StartNew();double previousEnter=0;
        var directMeasurements=new List<(long Id,double Realize,double Key,double Enter,double NextStart,double NextEditor,double Frame)>();
        // Optional memory-only observer on this grid and these two routed gestures.
        // Never print or pump between the two legitimate edits, or while timing the projection.
        var phases=mixed is not null && Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_PHASES")=="1"
            ? new List<(long Root,string Step,string Phase,double Ms)>(256) : null;
        bool firstReserved=false;
        try
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
            try
            {
                using var hold=new SqlCommand(mixed is null?
                    "SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc":
                    "SELECT p.id FROM dbo.positions p WITH(XLOCK,ROWLOCK,INDEX(1),FORCESEEK) WHERE p.id=@id AND EXISTS(SELECT 1 FROM dbo.systems s WHERE s.id=p.system_id AND s.contract_id=@doc)",conn,tx);
                hold.Parameters.AddWithValue("@id",candidates[0].Id);hold.Parameters.AddWithValue("@doc",document);hold.CommandTimeout=5;
                Need(Convert.ToInt32(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==candidates[0].Id,"missing held root");
                for(int i=0;i<2;i++)
                {
                    var r=candidates[i];var qty=Money.FromDouble((double)expected[i].Desired.Value!);
                    var text=qty.ToString("0.################",CultureInfo.InvariantCulture);
                    double nextStart=i==0?0:frame.Elapsed.TotalMilliseconds-previousEnter;
                    string step="realize";
                    Action<string,double>? record=phases is null?null:(phase,ms)=>phases.Add((r.Id,step,phase,ms));
                    using var observation=record is null?null:GridEditInteraction.ObserveInputPhases(grid,record);
                    var gesture=Stopwatch.StartNew();
                    var cell=ScopedEnterHarness.VisibleCell(grid,r,col);
                    if(cell is null){grid.ScrollIntoView(r,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,r,col);}
                    Need(cell is not null,"physical cell missing");
                    double realized=gesture.Elapsed.TotalMilliseconds;
                    step="click";
                    using(GridEditInteraction.MeasureInputPhase(grid,"routed_click"))
                        GridEditingChecks.Click(cell!,1);
                    if(restCopy)Need(!cell!.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,r),"single click must only select copied root");
                    step="first_key";
                    TextCompositionEventArgs input;
                    using(GridEditInteraction.MeasureInputPhase(grid,"routed_first_key"))
                        input=GridEditingChecks.TypeAtCell(cell!,text[..1]);
                    step="verify_editor";
                    TextBox? editor;
                    bool editorReady;
                    using(GridEditInteraction.MeasureInputPhase(grid,"lookup_and_verify"))
                    {
                        editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                        editorReady=input.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text==text[..1];
                    }
                    if(direct&&!editorReady)Console.WriteLine($"LINKED_COPY_DIRECT_REJECT root={r.Id} first_key_handled={input.Handled} editor_present={editor is not null} first_reserved={firstReserved} actual_attempt_ms={gesture.Elapsed.TotalMilliseconds:F2} since_prior_enter_ms={(i==0?0:frame.Elapsed.TotalMilliseconds-previousEnter):F2} write_pending={S("_scopedWritePending")} burst_running={Get(S("_scopedCellBurst"),"Running")}");
                    Need(editorReady,"no actual first-key editor");
                    double typed=gesture.Elapsed.TotalMilliseconds-realized;
                    double nextEditor=i==0?0:frame.Elapsed.TotalMilliseconds-previousEnter;
                    step="tail";
                    if(text.Length>1)
                        using(GridEditInteraction.MeasureInputPhase(grid,"routed_remaining_text"))
                            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,text[1..]));
                    step="enter";
                    var entered=Stopwatch.StartNew();ScopedEnterHarness.Enter(grid,record);double enterMs=entered.Elapsed.TotalMilliseconds;
                    previousEnter=frame.Elapsed.TotalMilliseconds;
                    step="post_enter";
                    Need(r.PreviewQtyText==EstimateVisualPolicy.Quantity(qty) && r.DisplayAmount==Money.Amount(qty,r.Source.Price),"immediate quantity or root amount missing");
                    if(direct)
                    {
                        // No dispatcher pump, logging, PendingCount wait, or
                        // SQL/worker observation before the next physical key.
                        if(i==0)firstReserved=Get(S("_scopedCellBurst"),"CompanyRows") is HashSet<long> rows&&rows.SetEquals([r.Id])&&
                            Get(S("_scopedCellBurst"),"Running") is true;
                        directMeasurements.Add((r.Id,realized,typed,enterMs,nextStart,nextEditor,frame.Elapsed.TotalMilliseconds));
                    }
                    else
                    {
                        if(i==0){Until(()=>S("_scopedQueue") is ContractCellSaveQueue {PendingCount:>0},"first real pending ACK");held=History().Length==0;}
                        if(restCopy)
                        {
                            Need(History().Length==0,"unexpected ACK while first copied root locked");
                            Console.WriteLine($"LINKED_COPY_GESTURE root={r.Id} realize_ms={realized:F2} first_key_ms={typed:F2} enter_ms={enterMs:F2} next_editor_ms={nextEditor:F2} immediate_root=true history=0 frame_ms={frame.Elapsed.TotalMilliseconds:F2}");
                        }
                    }
                }
                if(direct)
                {
                    Need(firstReserved&&Get(S("_scopedCellBurst"),"CompanyRows") is HashSet<long> both&&both.SetEquals(candidates.Select(r=>(long)r.Id))&&History().Length==0,
                        "both direct gestures must reserve the same exact local FIFO before ACK");
                }
                Until(()=>Get(S("_rootSaleMoney"),"Applied") is 2 && S("_rootSalePublished") is 2,"both canonical parent projections before ACK");
                if(direct)
                {
                    double groupMs=frame.Elapsed.TotalMilliseconds-previousEnter;
                    // The second command's SQL preparation follows the first
                    // exact own receipt in the same FIFO. Its local reservation
                    // and all displayed values are already complete.
                    using var inspect=new SqlCommand(mixed is null?"SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id=@@SPID AND session_id<>@@SPID":MixedPositionWaitSql,conn,tx){CommandTimeout=2};
                    bool blocked=false;
                    Until(()=>
                    {
                        if(!blocked)blocked=(long)inspect.ExecuteScalar()!>0;
                        return blocked&&S("_scopedQueue") is ContractCellSaveQueue {PendingCount:>0};
                    },"actual first native SQL blocked after both direct inputs");
                    var burst=S("_scopedCellBurst");
                    var accepted=(Get(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray();
                    held=blocked&&History().Length==0&&Get(burst,"CompanyRows") is HashSet<long> reserved&&reserved.SetEquals(candidates.Select(r=>(long)r.Id))&&
                        Get(burst,"Preparation") is Task {IsCompleted:false}&&accepted is [var first]&&
                        Get(first,"Command") is SqlWritePreparedCommand {Adapter:SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true}} command&&
                        command.Intent.Changes.Any(c=>c.Target==expected[0].Target&&c.Expected.Equals(expected[0].Expected)&&c.Desired.Equals(expected[0].Desired));
                    Need(held,"actual native first command and queued second local reservation not both proved");
                    Console.WriteLine($"LINKED_COPY_DIRECT_HELD local_reservations=2 accepted_native=1 second_awaits_own_receipt=true blocked=True history=0 both_projections=True projection_after_last_enter_ms={groupMs:F2} strict_50ms={directMeasurements[1].NextEditor<=50}");
                }
                var predicted=Get(S("_rootSaleMoney"),"Document") as EstimateDocument;
                if(restCopy)Need(History().Length==0,"visible projections must precede all ACKs");
                Need(predicted is not null,"missing exact held projection");
                heldProjection=predicted;
                string Actual(string control)=>((TextBlock)page.FindName(control)).Text;
                var labels=EstimateView.FormatEstimateMoneyLabels(predicted!,provisional:true);
                bool footer=Actual("TotalText")==N2(predicted!.Totals.Total)&&Actual("MaterialsText")==labels.Materials&&Actual("VatText")==labels.Vat;
                affectedSections=candidates.SelectMany(r=>
                {
                    var direct=predicted.Rows.Single(h=>h.IsSystem&&h.SystemId==r.Source.SystemId);
                    return direct.ParentSystemId is int parent?new[]{direct.SystemId,parent}:new[]{direct.SystemId};
                }).Distinct().ToArray();
                // The grid uses the shared ASCII-space formatter, whereas the
                // footer deliberately uses ru-RU (NBSP). Both are independently
                // exact; comparing the grid with footer's N2 is a false failure.
                bool groups=true;
                foreach(var id in affectedSections)
                {
                    var section=grid.Items.OfType<EditableEstimateRow>().Single(h=>h.IsSystem&&h.Source.SystemId==id);
                    var expectedAmount=predicted.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount;
                    var expectedText=EstimateVisualPolicy.AmountText(expectedAmount);
                    bool raw=section.OwnsSectionAmountPreview(expectedAmount),text=section.DisplayAmountText==expectedText;
                    groups&=raw&&text;
                    if(restCopy)Console.WriteLine($"LINKED_COPY_GROUP id={id} raw={raw} text={text} actual=[{section.DisplayAmountText}] expected=[{expectedText}] amount={expectedAmount.ToString(CultureInfo.InvariantCulture)}");
                }
                groupsAndFooter=footer&&groups;
                if(restCopy)Console.WriteLine($"LINKED_COPY_VISIBLE both_projections=true groups={groups} footer={footer} total_actual=[{Actual("TotalText")}] total_expected=[{labels.Total}] materials_actual=[{Actual("MaterialsText")}] materials_expected=[{labels.Materials}] vat_actual=[{Actual("VatText")}] vat_expected=[{labels.Vat}] groups_footer={groupsAndFooter} before_ack=true frame_ms={frame.Elapsed.TotalMilliseconds:F2}");
            }
            finally{tx.Rollback();}
        }
        catch(Exception ex){gestures=ex;}
        // The aggregate first_key_ms intentionally still includes the selection click
        // and editor verification for comparability. Per-step phases below are nested
        // inclusive values (and zero-duration hit counters), not additive latencies.
        foreach(var sample in directMeasurements)
            Console.WriteLine($"LINKED_COPY_DIRECT_GESTURE root={sample.Id} realize_ms={sample.Realize:F2} first_key_ms={sample.Key:F2} enter_ms={sample.Enter:F2} next_start_ms={sample.NextStart:F2} next_editor_ms={sample.NextEditor:F2} immediate_root=true no_diagnostic_wait=true frame_ms={sample.Frame:F2}");
        if(phases is not null)
            foreach(var group in phases.GroupBy(p=>(p.Root,p.Step,p.Phase)))
                Console.WriteLine(FormattableString.Invariant($"MIXED_LINKED_QTY_PHASE root={group.Key.Root} step={group.Key.Step} phase={group.Key.Phase} calls={group.Count()} sum_ms={group.Sum(p=>p.Ms):F3} max_ms={group.Max(p=>p.Ms):F3}"));
        Until(Idle,"confirmed real journal and terminal snapshot");
        var history=History();var terminal=Load();var image=before.Graph;
        for(int i=0;i<history.Length;i++)
        {
            var (cmd,res)=history[i];
            Need(i<2 && cmd.Adapter is SqlEstimateIdentityCommand writer && (!restCopy||writer.IsLinkedRestCopyQuantity==(mixed is null||i==0)) && res.Receipt is {} own && seen.Add(own.OperationId) &&
                series!.OwnReceipt(writer,own,session,tree!) is {} delta && delta.Target==expected[i].Target &&
                delta.Before.Equals(expected[i].Expected) && delta.After.Equals(expected[i].Desired),"unrecognised receipt; do not guess an inverse");
            image=image.ProjectCell(expected[i]);
        }
        Need(SqlLinkedFinancialGraph.Same(terminal.Graph,image) && terminal.StageDto.Totals==before.StageDto.Totals &&
            terminal.Journal-before.Journal==history.Length,"actual change extends beyond exact receipts; do not guess an inverse");
        addresses=Get(S("_scopedEstimateFinancial"),"LinkedQuantities") is SqlEstimateIdentityCommand.LinkedQuantitySeries {FromOwnReadback:true} &&
            S("_estimate") is EstimateDocument published && published.Totals==terminal.Parent.Totals;
        bool heldMatchesNative=heldProjection is not null&&heldProjection.Totals==terminal.Parent.Totals&&affectedSections.All(id=>
            heldProjection.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount==terminal.Parent.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount);
        if(restCopy)Console.WriteLine($"LINKED_COPY_TERMINAL receipts={history.Length} targeted={addresses} held_matches_native={heldMatchesNative} raw_graph={terminal.Graph.Cells.Count}");
        if(mixed is not null && gestures is null && history.Length==2)
        {
            Need(held&&groupsAndFooter&&addresses&&heldMatchesNative&&affectedSections.Any(id=>
                before.Parent.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount!=terminal.Parent.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount),
                "held UI differs from native terminal, group total did not change, or targeted receipt missing");
            VerifyMixedHistory(page,connection,nonce,session,before,terminal,expected,history,History,Load,Idle,Until);
            Console.WriteLine("MIXED_LINKED_QTY_NATIVE PASS forward=2 own_undo=4 own_redo=2 "+
                "same_fifo=true first_native_blocked=true second_before_ack=true groups_footer=true complete_graph_restored=true journal=8");
            return 0;
        }
        for(int i=history.Length-1;i>=0;i--)
        {
            var undo=(Button)page.FindName("UndoButton");Need(undo.IsEnabled,"real own Undo unavailable");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));int remaining=i;
            Until(()=>Idle()&&History().Length==remaining,"known own inverse");
        }
        var restored=Load();
        Need(SqlLinkedFinancialGraph.Same(restored.Graph,before.Graph)&&restored.Parent.Totals==before.Parent.Totals &&
            restored.StageDto.Totals==before.StageDto.Totals && restored.Journal-before.Journal==history.Length*2,"real Undo restore not proven");
        if(gestures is not null)throw new InvalidOperationException("Held WPF quantity input failed; known receipts restored",gestures);
        Need(history.Length==2&&seen.Count==2&&held&&groupsAndFooter&&addresses&&(!restCopy||heldMatchesNative),"incomplete held WPF / targeted SQL criterion");
        Console.WriteLine($"LINKED_QTY_HELD_NATIVE roots={string.Join(",",candidates.Select(r=>r.Id))} rest_copy={restCopy} direct={direct} receipts=2 own_undo=2 exact_stage=true targeted=true restored=true raw_graph={before.Graph.Cells.Count} journal_delta={restored.Journal-before.Journal}");return 0;
    }
}
