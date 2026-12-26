using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// CTX-034: real existing child-KP header rename, including unchanged/cancel
// and own history. No fixture business setup: the reviewed source stage exists.
internal static class RuntimeChildStageRenameChecks
{
    internal const string Flag="GMC_INPUT_CHILD_STAGE_RENAME_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_ChildStageRename_20261227C",
        Deployment="d897fb0e971e47e5922639ce88373492";
    private static readonly Guid DatabaseGuid=Guid.Parse("fa676e92-a802-482d-ac4d-c8401d55287a"),
        Epoch=Guid.Parse("ea32f63d-afe3-4f31-9c31-d1e4a7378dd5");
    private const int Parent=13,Stage=40,ObjectId=2;
    private static readonly int[] Family=[13,14,15,16,17,40];
    private const int Root=4718,Copy=16880;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","childStageRenameC-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("CHILD_STAGE_RENAME: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            catalog==Database&&guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Stage&&
            !File.Exists(AttemptPath),"exact fresh reviewed child-stage fixture required; never replay");
    }
    private sealed record Native(SqlStageRenameCommand.Original Original,IReadOnlyDictionary<int,DocRow> Metadata,
        SqlLinkedFinancialGraph.Snapshot Graph,string ContractCollateral,SqlWriteFeedCursor Cursor,long Journal);

    private static Native Read(string cs,string nonce,bool pristine=false)
    {
        SqlRuntimeAdmission.RequireEpoch(Epoch);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id=13 OR stage_of=13)=6
                AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=13)=2698
                AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=40)=743
                THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",DatabaseGuid);
            Need(verify.ExecuteScalar() is true,"wrong native test identity or exact parent/stage membership");
        }
        var original=SqlStageRenameCommand.Read(conn,tx,Parent,Stage,default);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var metadata=Family.ToDictionary(id=>id,id=>Workspace.ReadDocumentMetadata(conn,id,default,tx)
            ??throw new InvalidOperationException("Missing native family document "+id));
        var graph=SqlLinkedFinancialGraph.Read(conn,tx,Parent);
        SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        SqlWriteTarget C(long id,string field)=>new(SqlWriteEntity.Contract,id,field);
        bool Is(SqlWriteTarget target,object? value)=>graph.Cells.TryGetValue(target,out var cell)&&cell.MatchesNative(value);
        Need(original is { ObjectId:ObjectId,FullId:Parent,StageId:Stage,CompanyId:2,AgreementId:null,AgreementVersion:null }&&
            original.Epoch==Epoch&&cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial&&original.MatchesDisplayedChild(metadata[Stage])&&
            metadata[Parent] is {Id:Parent,ObjectId:ObjectId,CompanyId:2,StageOf:null,Locked:false,StageRest:false}&&
            graph.HasCompleteNativeSnapshot&&graph.HasOtherContract&&graph.OwnerId==Parent&&
            graph.Cells.Keys.Where(k=>k.Entity==SqlWriteEntity.Contract&&k.Field=="name").Select(k=>k.Id)
                .ToHashSet().SetEquals(Family.Select(id=>(long)id))&&
            graph.Cells.Keys.Count(k=>k.Entity==SqlWriteEntity.Position&&k.Field=="system_id")==5962&&
            Is(P(Root,"system_id"),604L)&&Is(P(Copy,"system_id"),1663L)&&Is(P(Copy,"stage_src"),(long)Root)&&
            Is(P(Root,"parent_id"),null)&&Is(P(Copy,"parent_id"),null)&&Is(P(Root,"stage_src"),null)&&
            Is(P(Root,"qty"),2d)&&Is(P(Copy,"qty"),2d)&&Is(P(Root,"price"),106d)&&Is(P(Copy,"price"),106d)&&
            Is(C(Stage,"stage_sum"),null)&&Is(C(Stage,"locked"),false)&&Is(C(Stage,"stage_rest"),false),
            "wrong exact reviewed mutable child, graph, sibling membership or source edge");
        // Preserve every raw contract field for all six family documents,
        // beyond the canonical graph; only the selected child's name is excluded.
        using var cmd=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@parent OR c.stage_of=@parent ORDER BY c.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@parent",Parent);
        using var r=cmd.ExecuteReader();
        var collateral=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(r.FieldCount);var idOrdinal=r.GetOrdinal("id");
            while(r.Read())
            {
                writer.Write(true);long id=SqlInteger.ReadInt64(r,idOrdinal);
                for(int i=0;i<r.FieldCount;i++)
                {
                    string field=r.GetName(i);writer.Write(field);
                    if(id!=Stage||field!="name")SqlNativeValueWitness.WriteEvidence(writer,r,i);
                }
            }
            writer.Write(false);
        });
        Need(r.NextResult()&&r.Read(),"missing native journal count");long journal=r.GetInt64(0);
        Need(!r.Read()&&!r.NextResult(),"ambiguous native snapshot");r.Close();
        if(pristine)Need(journal==0&&original.ParentName.Length==24&&original.Name.Length==29&&
            StageMutationPolicy.ComposeName(original.ParentName,StageMutationPolicy.EditableName(original.ParentName,original.Name))==original.Name,
            "fixture consumed or original stage prefix not exact");
        tx.Commit();return new(original,metadata,graph,collateral,cursor,journal);
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T match)yield return match;
            foreach(var descendant in Descendants<T>(child))yield return descendant;
        }
    }
    private static void Click(Button button)
    {
        Need(button.IsVisible&&button.IsEnabled,"actual button inaccessible "+button.Name);
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var baseline=Read(cs,nonce,pristine:true);
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Stage,Parent,StartedUtc=DateTime.UtcNow});
        var original=baseline.Original.Name;
        var suffix=StageMutationPolicy.EditableName(baseline.Original.ParentName,original);
        string editedSuffix=suffix+" [stage-rename-test]";
        string edited=StageMutationPolicy.ComposeName(baseline.Original.ParentName,editedSuffix);
        Need(suffix.Length>0&&suffix!=original&&edited!=original,"exact reviewed suffix missing");
        object? F(string name)=>page.GetType().GetField(name,Members)?.GetValue(page)??page.GetType().GetProperty(name,Members)?.GetValue(page);
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("missing child page main");
        var session=(Guid)F("_scopedSession")!;
        var button=(Button)page.FindName("EditTitleButton");
        var title=(TextBlock)page.FindName("TitleText");
        bool Current()=>main.IsCurrentEstimatePage(Stage,ObjectId,page)&&Equals(F("_scopedReadNonce"),nonce)&&
            Equals(F("_scopedSession"),session)&&Equals(F("_visibleEstimateMode"),"estimate");
        bool Failed()=>F("_serverConflict") is true||F("_saveError") is not null||F("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Guard()=>F("_estimate") is EstimateDocument snapshot&&
            typeof(EstimateView).GetMethod("CanStartScopedChildStageRename",Members)!.Invoke(page,[snapshot]) is true;
        // The real child rename guard now distinguishes only hidden, read-only
        // Materials prewarm from foreground activity. Do not manufacture a wait.
        bool Ready()=>Current()&&!page.CacheReadOrWriteInProgress&&
            !page.HasUnsettledCacheWrites&&F("_stageRenameOpening") is false&&!Failed()&&Guard();
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)F(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(string phase,Func<bool> until)
        {
            try { Program.PumpUntil(()=>Failed()||until(),phase); }
            finally
            {
                if(Failed()||!until())Console.WriteLine($"CHILD_STAGE_WAIT phase={phase} current={Current()} guard={Guard()} "+
                    $"transfer={page.CanTransferDocument} opening={F("_stageRenameOpening")} busy={page.CacheReadOrWriteInProgress} "+
                    $"unsettled={page.HasUnsettledCacheWrites} recovery={page.HasCellRecovery} status=<{((TextBlock)main.FindName("StatusText")).Text}>");
            }
            Need(!Failed()&&until(),phase+" failed; no replay");
        }
        void Frame(string name,long journal)
        {
            var a=Read(cs,nonce);
            var expected=baseline.Metadata[Stage] with {Name=name,Title=AgreementPresentation.FormatDocumentTitle(
                baseline.Metadata[Stage].KindTitle,baseline.Metadata[Stage].Number,baseline.Metadata[Stage].Date,name)};
            var target=new SqlWriteTarget(SqlWriteEntity.Contract,Stage,"name");
            Need(a.Journal==journal&&a.Original==(baseline.Original with {Name=name})&&a.ContractCollateral==baseline.ContractCollateral&&
                a.Metadata[Stage]==expected&&Family.Where(id=>id!=Stage).All(id=>a.Metadata[id]==baseline.Metadata[id])&&
                a.Graph.Cells.Count==baseline.Graph.Cells.Count&&baseline.Graph.Cells.ContainsKey(target)&&
                baseline.Graph.Cells.All(p=>a.Graph.Cells.TryGetValue(p.Key,out var value)&&
                    (p.Key==target?value.MatchesNative(name):p.Value.Equals(value))),
                "native stage name/collateral/family graph differs");
            Need(Current()&&F("_estimate") is EstimateDocument d&&d.ContractId==Stage&&
                F("_doc") is DocRow m&&a.Original.MatchesDisplayedChild(m)&&
                title.Text==StageMutationPolicy.DisplayTitle(expected,a.Metadata[Parent])&&
                F("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(a.Cursor),
                "visible stage title/current owner or checkpoint differs");
            Console.WriteLine($"CHILD_STAGE_FRAME stage={Stage} journal={journal} native_graph_cells={a.Graph.Cells.Count} name_exact=true");
        }
        bool promptDuringHiddenPrewarm=false;
        void Modal(string currentSuffix,string? next,bool cancel)
        {
            Need(Ready()&&button.IsVisible&&button.IsEnabled,"actual child rename guard not ready");
            var snapshot=F("_estimate");var doc=F("_doc");var floor=F("_scopedCursor");var visit=F("_scopedEstimateVisit");
            var feed=F("_scopedFeedCursor");var stageSeen=F("_scopedStageObservedCursor");var version=F("_inlineStagesVersion");
            var matVisit=F("_materialsFeedVisit");var sumVisit=F("_summaryFeedVisit");var totalVisit=F("_totalsFeedVisit");
            var capturedNonce=F("_scopedReadNonce");var capturedSession=F("_scopedSession");var capturedConnection=F("_sqlConnectionString");
            // Observe the existing exact owner predicate using the same snapshot at the
            // actual click, not a second reader or a guessed substitute for Current().
            var owner=(Func<bool>)typeof(EstimateView).GetMethod("CaptureScopedStageOwner",Members)!
                .Invoke(page,new object?[]{null,nonce,false})!;
            bool NestedWithoutHidden()=>typeof(EstimateView).GetMethod("HasNestedCacheActivityFor",Members)!
                .Invoke(page,[true]) is true;
            bool EstimateReady()=>snapshot is EstimateDocument&&typeof(EstimateView).GetMethod("ScopedEstimateReady",Members)!
                .Invoke(page,[snapshot]) is true;
            bool opened=false;Exception? error=null;
            string? last=null;var observations=new List<string>();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            void Observe(string transition)
            {
                string state=$"opening={F("_stageRenameOpening")} guard={Guard()} estimate_ready={EstimateReady()} captured_owner={owner()} "+
                    $"current={Current()} transfer={page.CanTransferDocument} nested={page.HasNestedCacheActivity} "+
                    $"nested_without_hidden={NestedWithoutHidden()} nested_async={page.NestedCacheAsyncInProgress} "+
                    $"doc_same={ReferenceEquals(doc,F("_doc"))} estimate_same={ReferenceEquals(snapshot,F("_estimate"))} "+
                    $"floor_same={ReferenceEquals(floor,F("_scopedCursor"))} feed_same={ReferenceEquals(feed,F("_scopedFeedCursor"))} "+
                    $"stage_seen_same={ReferenceEquals(stageSeen,F("_scopedStageObservedCursor"))} visit_same={Equals(visit,F("_scopedEstimateVisit"))} "+
                    $"inline_version_same={Equals(version,F("_inlineStagesVersion"))} mat_visit_same={Equals(matVisit,F("_materialsFeedVisit"))} "+
                    $"summary_visit_same={Equals(sumVisit,F("_summaryFeedVisit"))} totals_visit_same={Equals(totalVisit,F("_totalsFeedVisit"))} "+
                    $"nonce_same={Equals(capturedNonce,F("_scopedReadNonce"))} session_same={Equals(capturedSession,F("_scopedSession"))} "+
                    $"connection_same={Equals(capturedConnection,F("_sqlConnectionString"))} same_window={ReferenceEquals(main,Window.GetWindow(page))} "+
                    $"busy={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} recovery={page.HasCellRecovery} "+
                    $"materials_loading={F("_materialsLoading")} prewarm={F("_materialsLoadingAsPrewarm")} scheduled={F("_materialsPrewarmScheduled")} "+
                    $"status=<{((TextBlock)main.FindName("StatusText")).Text}>";
                if(transition=="poll"&&state==last)return;
                last=state;observations.Add($"CHILD_STAGE_RENAME_STATE phase={transition} ms={watch.Elapsed.TotalMilliseconds:F3} {state}");
            }
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>Observe("poll");
            RoutedEventHandler clickReturn=(_,_)=>Observe("routed_click");
            button.AddHandler(Button.ClickEvent,clickReturn,true);
            Observe("before_click");timer.Start();
            try
            {
                CostTabToolbarChecks.OpenModal<PromptDialog>(()=>Click(button),dialog=>
                {
                    try
                    {
                        Observe("prompt_found");
                        promptDuringHiddenPrewarm|=owner()&&Current()&&!page.CanTransferDocument&&F("_materialsLoading") is true&&
                            F("_materialsLoadingAsPrewarm") is true&&!NestedWithoutHidden();
                        Need(dialog.Owner==main&&Current()&&ReferenceEquals(snapshot,F("_estimate"))&&ReferenceEquals(doc,F("_doc"))&&
                            ReferenceEquals(floor,F("_scopedCursor"))&&Equals(visit,F("_scopedEstimateVisit"))&&
                            F("_stageRenameOpening") is true&&dialog.RawValue==currentSuffix,"wrong stage prompt suffix or owner");
                        var input=Descendants<TextBox>(dialog).Single();
                        if(next is not null)input.Text=next;
                        opened=true;
                        Click(Descendants<Button>(dialog).Single(b=>b.IsCancel==cancel));
                    }
                    catch(Exception ex){error=ex;dialog.DialogResult=false;}
                });
            }
            finally
            {
                timer.Stop();button.RemoveHandler(Button.ClickEvent,clickReturn);Observe("final");
                foreach(var line in observations)Console.WriteLine(line);
            }
            Need(opened&&error is null,"actual rename prompt failed: "+error?.Message);
        }
        Wait("current child stage ready",Ready);Frame(original,0);
        Need(History().Length==0&&History(false).Length==0,"history not fresh");
        Modal(suffix,editedSuffix,cancel:true);Wait("cancel stage draft",Ready);Frame(original,0);
        Modal(suffix,null,cancel:false);Wait("same stage name",Ready);Frame(original,0);
        Need(History().Length==0&&History(false).Length==0,"no-op created own history");
        Console.WriteLine("CHILD_STAGE_PROMPT prefix_exact=true cancel_no_write=true same_no_write=true");
        var operations=new HashSet<Guid>();
        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,string before,string after)
        {
            var cmd=step.Command;
            Need(cmd.Adapter is SqlStageRenameCommand&&operations.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,Stage,"name")&&
                change.Expected.MatchesNative(before)&&change.Desired.MatchesNative(after),"wrong stage rename intent/owner");
            var rename=(SqlStageRenameCommand)cmd.Adapter;
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
            rename.VerifyTerminalRename(conn,tx);
            Need(rename.ReadReceiptName(conn,tx,Stage,default)==after&&receipt.Changes.Count==1,"native stage receipt readback mismatch");
            tx.Commit();
            Console.WriteLine($"CHILD_STAGE_RECEIPT operation={cmd.Intent.OperationId:D} native=true");
        }
        Modal(suffix,editedSuffix,cancel:false);
        Wait("child stage rename authoritative",()=>Ready()&&History().Length==1&&F("_doc") is DocRow m&&m.Name==edited);
        Frame(edited,1);Verify(History()[^1],original,edited);
        // Existing stage history has its own strict transfer guard; let the actual
        // button become available naturally without editing or cancelling anything.
        var undo=(Button)page.FindName("UndoButton");
        Wait("own stage Undo naturally available",()=>Ready()&&page.CanTransferDocument&&undo.IsVisible&&undo.IsEnabled);
        Click(undo);
        Wait("child stage own Undo authoritative",()=>Ready()&&History().Length==0&&History(false).Length==1&&
            F("_doc") is DocRow m&&m.Name==original);
        Frame(original,2);Verify(History(false)[^1],edited,original);
        Need(operations.Count==2,"wrong history receipt count");
        Console.WriteLine($"CHILD_STAGE_RENAME_OVERLAP actual_prompt_found_while_hidden_materials_prewarm={promptDuringHiddenPrewarm}");
        Need(promptDuringHiddenPrewarm,"functional history restored, but the proven hidden Materials-prewarm overlap was not observed");
        Console.WriteLine("CHILD_STAGE_RENAME PASS: actual child header PromptDialog suffix; Cancel and unchanged Save journal0; exact name Save/own Undo two receipts and entire canonical family graph plus raw contracts restored.");
        return 0;
    }
}
