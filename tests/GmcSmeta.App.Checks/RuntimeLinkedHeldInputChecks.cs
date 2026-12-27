using System.Data;
using System.Diagnostics;
using System.Globalization;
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

// Diagnostic of actual copied root input while its first SQL transaction is
// deliberately outstanding. No private editor/queue invocation, no retry,
// no artificial warming, and every known own receipt is inverted exactly.
internal static partial class RuntimeLinkedHeldInputChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_LinkedInputHeld_20261226",Deployment="04cd1dfd3fdf47caa5bace6411c5c11e";
    private static readonly Guid DatabaseGuid=Guid.Parse("4af3f64f-db18-43ca-ac5f-5b057a1fee17"),Epoch=Guid.Parse("64fc23cd-1587-4579-91cd-3ebcd749078c");
    private const int Document=13,Stage=40;
    private static readonly (int Root,int? MutableCopy)[] Addressed=[(4718,16880),(6919,17469),(6361,null)];
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Get(object? obj,string name)=>obj?.GetType().GetField(name,Members)?.GetValue(obj)??obj?.GetType().GetProperty(name,Members)?.GetValue(obj);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("LINKED_HELD_INPUT: "+why);}
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static string N2(decimal n)=>n.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
    private sealed record NativeImage(SqlWriteFeedCursor Cursor,SqlLinkedFinancialGraph.Snapshot Graph,EstimateDocument Parent,EstimateDocument StageDto,long Journal);
    private sealed record Candidate(EditableEstimateRow Row,int? MutableCopy,string Input,decimal Price,SqlWriteChange[] Changes,bool SeriesReady)
    { internal long Id=>Row.Id; }
    private sealed record Paint(string Price,string Amount,string Section,string? ParentSection);
    private sealed record Frame(IReadOnlyDictionary<long,Paint> Rows,string Materials,string Total,string Vat);

    private static NativeImage Read(string connection,string nonce,Guid? expectedEpoch=null,int stageId=Stage,int ownerId=Document)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==(expectedEpoch??Epoch)&&!cursor.IsPartial,"native generation changed");
        var graph=SqlLinkedFinancialGraph.Read(conn,tx,ownerId);
        var parent=EstimateReader.LoadSqlAsync(conn,ownerId,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        var stage=EstimateReader.LoadSqlAsync(conn,stageId,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        var count=(long)cmd.ExecuteScalar()!;tx.Commit();return new(cursor,graph,parent,stage,count);
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_HELD_INPUT_ONLY")=="1"&&document==Document&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==Database&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==DatabaseGuid&&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment&&
            Environment.GetEnvironmentVariable("GMC_COST_EPOCH")==Epoch.ToString("D")&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only exact disposable fixture");
        object? S(string name)=>Get(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null;
        int Pending()=>S("_scopedQueue") is ContractCellSaveQueue q?q.PendingCount:0;
        bool Outstanding()=>S("_scopedWritePending") is true||Pending()>0||page.HasUnsettledCacheWrites;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Bounded(string name,Func<bool> until)
        {
            var watch=Stopwatch.StartNew();Program.PumpUntil(()=>until()||Unsafe()||watch.ElapsedMilliseconds>3000,name);
        }
        string State()=> $"queue={Pending()} preparing={S("_scopedWritePending")} pending_writes={S("_pendingWrites")} burst={S("_scopedCellBurst") is not null} readback={S("_saveAwaitingReadback")} conflict={Unsafe()}";
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Idle()||Unsafe(),"linked real parent ready");
        var before=Read(connection,nonce);var initialBasis=S("_scopedEstimateFinancial");
        var original=Get(initialBasis,"Original") as SqlFinancialGraphOriginal??throw new InvalidOperationException("Missing real graph");
        var series=Get(initialBasis,"LinkedPriceSeries") as SqlFinancialGraphCommand.LinkedLiteralPriceSeries;
        var displayed=(EstimateDocument)S("_estimate")!;var session=(Guid)S("_scopedSession")!;
        Need(!Unsafe()&&History().Length==0&&History(false).Length==0&&before.Journal==0&&page.CacheRowWeight>=2500&&
            original.Identity is {ContractId:Document,CompanyId:2,StageOf:null,Locked:false}&&original.FixtureNonce==nonce&&
            displayed is {MoneyFromStages:true,SmrMode:"sum",Locked:false}&&displayed.Totals==before.Parent.Totals&&
            original.Graph.HasOtherContract&&original.Graph.HasCompleteNativeSnapshot&&SqlLinkedFinancialGraph.Same(original.Graph,before.Graph)&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Cursor)&&ReferenceEquals(Get(initialBasis,"Cursor"),floor),"fresh exact linked parent graph required");
        var grid=(DataGrid)page.FindName("EstimateGrid");var column=grid.Columns.Single(c=>c.SortMemberPath=="price"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem&&!r.IsVirtual&&!r.IsSub&&!r.IsGroup);
        EditableEstimateRow Header(int id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==id);
        var candidates=new List<Candidate>();
        foreach(var (id,copy) in Addressed)
        {
            var row=Row(id);var p=before.Graph.Cells;var raw=p[P(id,"price")];var map=p[P(id,"formulas")];
            Need(SqlFinancialGraphCommand.SupportsCell(original,id,"price")&&row.Source.Qty>0m&&row.Source.Price>0m&&
                !row.OutOfKp&&!row.IsAreaSummary&&row.Source.ParentPositionId is null&&raw.Value is double old&&Money.FromDouble(old)==row.Source.Price&&
                SqlFormulaKeyEvidence.Read(map,"price").Value is null,"reviewed direct root not supported: "+id);
            var price=Money.Round2(row.Source.Price+1.25m);string input=price.ToString("0.00",CultureInfo.InvariantCulture);
            var next=SqlServerDatabase.PrepareScopedPurchasePrice(raw,map,input,"price");
            var changes=new List<SqlWriteChange>{new(P(id,"price"),raw,next.Price),new(P(id,"formulas"),map,next.Formulas)};
            var copies=p.Where(c=>c.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"}&&c.Value.MatchesNative((long)id)).Select(c=>c.Key.Id).ToArray();
            Need(copies.Length==1,"exact one reviewed native copy required");
            var copyId=copies[0];var stageSystem=(long)p[P(copyId,"system_id")].Value!;
            var stageOwner=(long)p[new(SqlWriteEntity.System,stageSystem,"contract_id")].Value!;
            bool mutable=p[new(SqlWriteEntity.Contract,stageOwner,"stage_sum")].Value is null&&p[new(SqlWriteEntity.Contract,stageOwner,"locked")].MatchesNative(false)&&
                p[new(SqlWriteEntity.Contract,stageOwner,"stage_rest")].MatchesNative(false);
            Need(copy.HasValue?mutable&&copyId==copy.Value&&stageOwner==Stage&&p[P(copyId,"price")].Equals(raw):!mutable,"copy topology changed");
            if(copy.HasValue)changes.Add(new(P(copyId,"price"),raw,next.Price));
            bool ready=series?.CanReserve(original,displayed,row.Source)==true&&series.TryLiteral(original,displayed,row.Source,input,out _);
            candidates.Add(new(row,copy,input,price,changes.ToArray(),ready));
            Console.WriteLine($"LINKED_HELD_CANDIDATE root={id} system={row.Source.SystemId} mutable_copy={copy.HasValue} series_ready={ready} addressed_only={series?.RootOnlyPrice}");
        }
        Need(candidates.Count==3&&candidates.Select(c=>c.Row.Source.SystemId).Distinct().Count()==3,"reviewed distinct system roots missing");
        var headers=candidates.Select(c=>c.Row.Source.SystemId).Distinct().ToDictionary(x=>x,Header);
        // ParentSystemId is on the section rather than its leaf; pin any
        // actual ancestor header outside measured input.
        foreach(var h in headers.Values.ToArray())if(h.Source.ParentSystemId is int parent&&!headers.ContainsKey(parent))headers[parent]=Header(parent);
        Frame Capture(bool rebind=false)
        {
            var result=new Dictionary<long,Paint>();
            foreach(var c in candidates)
            {
                var row=rebind?Row(c.Id):c.Row;var h=rebind?Header(row.Source.SystemId):headers[row.Source.SystemId];
                string? parent=h.Source.ParentSystemId is int parentId?(rebind?Header(parentId):headers[parentId]).DisplayAmountText:null;
                result[c.Id]=new(row.PreviewPriceText,row.DisplayAmountText,h.DisplayAmountText,parent);
            }
            return new(result,((TextBlock)page.FindName("MaterialsText")).Text,((TextBlock)page.FindName("TotalText")).Text,((TextBlock)page.FindName("VatText")).Text);
        }
        var initial=Capture();var attempted=new List<Candidate>();var admitted=new HashSet<long>();var observations=new List<string>();
        double firstEnter=double.NaN;var afterA=Stopwatch.StartNew();Frame? held=null;bool tabSwitched=false,queueHeld=false;Exception? observation=null;
        bool Gesture(Candidate candidate,string phase,bool first)
        {
            var begin=Stopwatch.StartNew();var cell=ScopedEnterHarness.VisibleCell(grid,candidate.Row,column);bool visible=cell is not null;
            if(cell is null){grid.ScrollIntoView(candidate.Row,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,candidate.Row,column);}
            double locateMs=begin.Elapsed.TotalMilliseconds;
            Need(cell is not null,"actual target cell unavailable");
            var key=Stopwatch.StartNew();GridEditingChecks.Click(cell!,1);
            bool selected=!cell!.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,candidate.Row)&&ReferenceEquals(grid.CurrentCell.Column,column);
            var typed=selected?GridEditingChecks.TypeAtCell(cell,candidate.Input[..1]):null;
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            bool accepted=selected&&typed?.Handled==true&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text==candidate.Input[..1];
            double keyMs=key.Elapsed.TotalMilliseconds,nextMs=afterA.Elapsed.TotalMilliseconds;
            if(!accepted)
            {
                if(GridEditInteraction.EditingCellContent(grid) is not null){grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                observations.Add($"LINKED_HELD_KEY root={candidate.Id} phase={phase} visible={visible} located_ms={locateMs:F1} key_ms={keyMs:F1} A_enter_to_key_ms={nextMs:F1} editor=false selected={selected} {State()}");
                return false;
            }
            if(candidate.Input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,candidate.Input[1..]));
            Need(NumberText.Parse(editor!.Text)==candidate.Price,"actual input differs");
            attempted.Add(candidate);var enter=Stopwatch.StartNew();ScopedEnterHarness.Enter(grid);double enterMs=enter.Elapsed.TotalMilliseconds;
            if(first){firstEnter=enterMs;afterA=enter;}
            if(Outstanding())admitted.Add(candidate.Id);
            bool immediate=candidate.Row.PreviewPriceText==EstimateVisualPolicy.Money(candidate.Price)&&
                candidate.Row.DisplayAmountText==EstimateVisualPolicy.AmountText(Money.Amount(candidate.Row.Source.Qty,candidate.Price));
            observations.Add($"LINKED_HELD_KEY root={candidate.Id} phase={phase} visible={visible} located_ms={locateMs:F1} key_ms={keyMs:F1} A_enter_to_key_ms={nextMs:F1} editor=true enter_ms={enterMs:F1} immediate_row={immediate} {State()}");
            return true;
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc",conn,tx);
                hold.Parameters.AddWithValue("@id",candidates[0].Id);hold.Parameters.AddWithValue("@doc",Document);hold.CommandTimeout=5;
                Need(Convert.ToInt64(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==candidates[0].Id,"A native hold missing");
                Need(Gesture(candidates[0],"cold",true)&&Outstanding(),"first actual copied root not pending");
                // Observe actual queue admission, not an arbitrary sleep. A
                // full copied root prepares off-dispatcher; this entire interval
                // is charged to Enter-to-next, never advertised as hot input.
                Bounded("real SQL queue admission while native A held",()=>Pending()>0);
                queueHeld=Pending()>0&&History().Length==0&&!Unsafe();
                observations.Add($"LINKED_HELD_QUEUE actual={queueHeld} first_enter_ms={firstEnter:F1} A_enter_to_queue_ms={afterA.Elapsed.TotalMilliseconds:F1} {State()}");
                if(queueHeld)
                {
                    Gesture(candidates[1],"next_copied_while_native_held",false);
                    if(Pending()>0&&!Unsafe())Gesture(candidates[2],"next_fixed_control_while_native_held",false);
                }
                held=Capture();
                if(queueHeld&&!Unsafe())
                {
                    var tab=Stopwatch.StartNew();((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
                    tabSwitched=Equals(S("_visibleEstimateMode"),"materials")&&((Border)page.FindName("MaterialsPanel")).IsVisible;
                    observations.Add($"LINKED_HELD_TAB requested=true visible={tabSwitched} request_ms={tab.Elapsed.TotalMilliseconds:F1} queue_held={Pending()>0} {State()}");
                }
                Need(History().Length==0&&!Unsafe(),"A ACK escaped hold or unresolved write");
            }
            catch(Exception ex){observation=ex;}
            finally{tx.Rollback();}
        }
        foreach(var line in observations)Console.WriteLine(line);
        Program.PumpUntil(()=>Unsafe()||Idle(),"known linked native receipt publication");
        Need(!Unsafe(),"unknown native result: no replay/inverse");
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;Program.PumpUntil(()=>Unsafe()||Idle(),"linked native frame");
        var history=History();var operations=new HashSet<Guid>();var confirmed=new List<Candidate>();var prefixes=new List<SqlLinkedFinancialGraph.Snapshot>{before.Graph};
        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) own,Candidate c,SqlLinkedFinancialGraph.Snapshot old,SqlLinkedFinancialGraph.Snapshot next)
        {
            var cmd=own.Command;var receipt=own.Result.Receipt;
            var expected=c.Changes.Where(x=>!x.Expected.Equals(x.Desired)).Select(x=>x.Target).ToHashSet();
            Need(cmd.Adapter is SqlFinancialGraphCommand writer&&SqlLinkedFinancialGraph.Same(writer.Original.Graph,old)&&SqlLinkedFinancialGraph.Same(writer.ExpectedGraph,next)&&
                SqlWriteReceipt.IsConfirmed(session,cmd.Intent,own.Result)&&receipt is not null&&operations.Add(cmd.Intent.OperationId)&&
                receipt.Changes.Where(x=>!x.Before.Equals(x.After)).Select(x=>x.Target).ToHashSet().SetEquals(expected)&&
                receipt.Changes.All(x=>old.Cells.TryGetValue(x.Target,out var b)&&next.Cells.TryGetValue(x.Target,out var a)&&b.Equals(x.Before)&&a.Equals(x.After)),"actual own linked receipt/target mismatch; no guessed inverse");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);using var r=sql.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"actual journal mismatch");
        }
        foreach(var own in history)
        {
            var c=attempted.Single(c=>own.Command.Intent.Changes.Any(x=>x.Target==P(c.Id,"price")&&x.Desired.Equals(c.Changes[0].Desired)));
            var next=prefixes[^1].ProjectCells(c.Changes.Where(x=>!x.Expected.Equals(x.Desired)).ToArray());Verify(own,c,prefixes[^1],next);prefixes.Add(next);confirmed.Add(c);
        }
        var terminal=Read(connection,nonce);var final=Capture(rebind:true);
        Need(terminal.Journal==history.Length&&SqlLinkedFinancialGraph.Same(terminal.Graph,prefixes[^1]),"actual native linked terminal graph mismatch; no guessed inverse");
        bool terminalPublished=S("_estimate") is EstimateDocument current&&current.Totals==terminal.Parent.Totals&&current.Statistics==terminal.Parent.Statistics&&
            final.Total==N2(terminal.Parent.Totals.Total)&&final.Materials==N2(terminal.Parent.VatTop?terminal.Parent.Totals.Materials:terminal.Parent.Statistics.Materials)&&
            final.Vat.EndsWith(N2(terminal.Parent.Totals.Vat)+" \u20BD",StringComparison.Ordinal);
        bool sameRows=held is not null&&confirmed.Count>0&&confirmed.All(c=>held.Rows[c.Id].Price==final.Rows[c.Id].Price&&held.Rows[c.Id].Amount==final.Rows[c.Id].Amount);
        bool sameGroups=held is not null&&confirmed.Count>0&&confirmed.All(c=>held.Rows[c.Id].Section==final.Rows[c.Id].Section&&held.Rows[c.Id].ParentSection==final.Rows[c.Id].ParentSection);
        bool sameFooter=held is not null&&confirmed.Count>0&&held.Materials==final.Materials&&held.Total==final.Total&&held.Vat==final.Vat;
        for(int i=confirmed.Count-1;i>=0;i--)
        {
            Need(page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"actual own inverse unavailable");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int expectedCount=i;Program.PumpUntil(()=>Unsafe()||Idle()&&History().Length==expectedCount,"own linked inverse");
            Need(!Unsafe()&&History(false).Length==confirmed.Count-i,"known own inverse refused");
            Verify(History(false)[^1],confirmed[i],prefixes[i+1],prefixes[i]);
            var snapshot=Read(connection,nonce);Need(snapshot.Journal==history.Length+confirmed.Count-i&&SqlLinkedFinancialGraph.Same(snapshot.Graph,prefixes[i]),"inverse changed other native graph");
        }
        var restored=Read(connection,nonce);var restoredFrame=Capture(rebind:true);
        Need(restored.Journal==history.Length*2&&operations.Count==history.Length*2&&SqlLinkedFinancialGraph.Same(restored.Graph,before.Graph)&&
            restored.Parent.Totals==before.Parent.Totals&&restored.StageDto.Totals==before.StageDto.Totals&&
            initial.Rows.All(p=>restoredFrame.Rows[p.Key]==p.Value)&&initial.Materials==restoredFrame.Materials&&initial.Total==restoredFrame.Total&&initial.Vat==restoredFrame.Vat,"full exact native/visible restore missing");
        bool feature=queueHeld&&confirmed.Count==3&&admitted.Count==3&&terminalPublished&&sameRows&&sameGroups&&sameFooter&&tabSwitched;
        Console.WriteLine($"LINKED_HELD_RESULT candidates=3 editor_attempts={attempted.Count} commit_gestures_while_pending={admitted.Count} confirmed={confirmed.Count} terminal_published={terminalPublished} queue_held={queueHeld} copied_A_series={candidates[0].SeriesReady} copied_B_series={candidates[1].SeriesReady} control_series={candidates[2].SeriesReady} rows_before_ack={sameRows} groups_before_ack={sameGroups} footer_before_ack={sameFooter} tab_before_ack={tabSwitched} own_journal={operations.Count} native_restored=true diagnostic_ok=true feature_pass={feature}");
        if(observation is not null)throw new InvalidOperationException("Actual linked held diagnostic failed; known own writes restored",observation);
        return feature?0:1;
    }
}
