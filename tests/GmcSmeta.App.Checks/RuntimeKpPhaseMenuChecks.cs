using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;

namespace GmcSmeta.App.Checks;

// CTX-023: actual header menu and its existing typed phase/own inverse,
// exact fresh DB only. Never invoke CreateKpPhase to perform the UI write.
internal static class RuntimeKpPhaseMenuChecks
{
    internal const string Flag="GMC_INPUT_KP_PHASE_MENU_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const int DefaultDocument=24,DefaultObjectId=1,DefaultPositions=47;
    private sealed record Fixture(string Database,string Deployment,Guid DatabaseGuid,Guid Epoch,string Attempt,
        int Document=DefaultDocument,int ObjectId=DefaultObjectId,int Positions=DefaultPositions,
        string InitialPhase="",string AlternatePhase="prices",bool SingleRoundtrip=false,long? ExpectedIncomingBase=null);
    private static readonly Fixture FixtureA=new("GmcSmetaPilot_Test_Dot_KpPhase_20261227A",
        "b0e8e251de4b4115b4c69e298b2df551",Guid.Parse("ea7ac9b0-0e39-4402-a7ce-7b08b88a8e60"),
        Guid.Parse("0543e5e6-fb8e-40fd-9728-63d83229e484"),"kpPhaseA-attempt.json");
    private static readonly Fixture FixtureB=new("GmcSmetaPilot_Test_Dot_KpPhase_20261227B",
        "bf53cda60a28422fac9b5484dd3369ce",Guid.Parse("e36ff6cc-6033-4008-b0eb-cb0fd0abfc62"),
        Guid.Parse("629b5fd7-8994-48be-8f70-e1f8029530b0"),"kpPhaseB-attempt.json");
    private static readonly Fixture FixtureC=new("GmcSmetaPilot_Test_Dot_KpPhase_20261227C",
        "ad1788c1cc7e438b875225e5e437916d",Guid.Parse("ba6e398b-35c7-4ce5-9208-11ed685aa5ed"),
        Guid.Parse("12d30ce5-3da5-493d-ae13-b3f1ad9d60ec"),"kpPhaseC-attempt.json");
    private static readonly Fixture FixtureGateA=new("GmcSmetaPilot_Test_Dot_FinalQA_KpPhaseGate_20261227A",
        "269f4b0559cf44eeb4bf1f75760690e5",Guid.Parse("554b3f25-6eea-4eb8-a188-2188b1ac814d"),
        Guid.Parse("844c6085-e312-4d67-bff8-287d2d61cb54"),"finalQAKpPhaseGateA-attempt.json",
        Document:39,ObjectId:13,Positions:16,InitialPhase:"prices",AlternatePhase:"review",
        SingleRoundtrip:true,ExpectedIncomingBase:0);
    private static readonly Fixture FixtureGateB=new("GmcSmetaPilot_Test_Dot_FinalQA_KpPhaseGate_20261227B",
        "01ec6e9bd41c42f08cd8ee487a6e039a",Guid.Parse("792bba73-bc87-405f-bd24-f342c33f042c"),
        Guid.Parse("6265725d-39ed-417e-9351-f9cefb4172f5"),"finalQAKpPhaseGateB-attempt.json",
        Document:39,ObjectId:13,Positions:16,InitialPhase:"prices",AlternatePhase:"review",
        SingleRoundtrip:true,ExpectedIncomingBase:0);
    private static Fixture? _fixture;
    private static Fixture CurrentFixture=>_fixture??throw new InvalidOperationException("Exact KP phase fixture not selected");
    private static string Database=>CurrentFixture.Database;
    private static string Deployment=>CurrentFixture.Deployment;
    private static Guid DatabaseGuid=>CurrentFixture.DatabaseGuid;
    private static Guid Epoch=>CurrentFixture.Epoch;
    private static int Document=>CurrentFixture.Document;
    private static int ObjectId=>CurrentFixture.ObjectId;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",CurrentFixture.Attempt);
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Get(object o,string name)=>o.GetType().GetField(name,Members)?.GetValue(o)??o.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("KP_PHASE_MENU: "+why);}
    internal static void RequireTarget(string catalog,Guid databaseGuid,string deployment,Guid epoch,int document)
    {
        var selected=new[]{FixtureA,FixtureB,FixtureC,FixtureGateA,FixtureGateB}.SingleOrDefault(f=>f.Database==catalog&&f.DatabaseGuid==databaseGuid&&
            f.Deployment==deployment&&f.Epoch==epoch)
            ??throw new InvalidOperationException("Exact reviewed KP phase fixture required");
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            document==selected.Document&&(_fixture is null||ReferenceEquals(_fixture,selected)),
            "exact fresh reviewed test identity required; never replay");
        _fixture=selected;
        Need(!File.Exists(AttemptPath),"phase fixture attempt already consumed; never replay");
    }
    internal sealed record Native(Command.Basis Basis,DocRow Metadata,SqlLinkedFinancialGraph.Snapshot Graph,
        SqlWriteFeedCursor Cursor,long Journal,long? IncomingBase=null);

    private static Native Read(string cs,string nonce,bool pristine=false)
    {
        var fixture=CurrentFixture;
        var native=ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,
            pristine:pristine&&fixture.InitialPhase.Length==0,
            includeNumberAdmission:fixture.ExpectedIncomingBase.HasValue,
            document:fixture.Document,objectId:fixture.ObjectId,positions:fixture.Positions);
        if(pristine)Need(native.Journal==0&&native.Basis.Controls!.KpPhase==fixture.InitialPhase,
            "fixture consumed or exact original native phase differs");
        if(fixture.ExpectedIncomingBase is { } incoming)
            Need(native.IncomingBase==incoming,"exact incoming base count differs");
        return native;
    }

    // Shared exact reviewed standalone native oracle; defaults retain doc24, after the caller's target guard.
    internal static Native ReadStandaloneNative(string cs,string nonce,string database,Guid databaseGuid,Guid epoch,bool pristine=false,bool includeNumberAdmission=false, int document=DefaultDocument,int objectId=DefaultObjectId,int positions=DefaultPositions)
    {
        SqlRuntimeAdmission.RequireEpoch(epoch);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.id=@doc AND c.object_id=@obj AND c.company_id=2
                    AND c.kind=N'kp' AND c.locked=0 AND c.stage_of IS NULL AND c.stage_rest=0 AND c.agreement_id IS NULL
                    AND c.base_contract_id IS NULL)
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=@doc)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@doc)
                AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc)=@positions
                THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",databaseGuid);verify.Parameters.AddWithValue("@doc",document);
            verify.Parameters.AddWithValue("@obj",objectId);verify.Parameters.AddWithValue("@positions",positions);
            Need(verify.ExecuteScalar() is true,"wrong native test identity/owner");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial,"invalid native checkpoint");
        var basis=Command.ReadInSnapshot(conn,tx,document,objectId,epoch,default,includeNumberAdmission:includeNumberAdmission);
        var metadata=Workspace.ReadDocumentMetadata(conn,document,default,tx)??throw new InvalidOperationException("native metadata absent");
        var graph=SqlLinkedFinancialGraph.Read(conn,tx,document);
        using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        long journal=(long)count.ExecuteScalar()!;
        Need(basis is {Card:null,Controls:not null}&&basis.Id==document&&basis.Identity.ObjectId==objectId&&
            basis.Identity.CompanyId==2&&basis.Identity.DocumentKind=="kp"&&
            metadata is {CompanyId:2,Kind:"kp",StageOf:null,Locked:false,StageRest:false,IsKpArchived:false}&&
            metadata.Id==document&&metadata.ObjectId==objectId&&
            graph.HasCompleteNativeSnapshot&&!graph.HasOtherContract,
            "native header is not ordinary reviewed KP");
        if(pristine)Need(journal==0&&basis.Controls!.KpPhase=="","fixture consumed or original native empty phase differs");
        long? incoming=null;
        if(includeNumberAdmission)
        {
            using var references=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.contracts WHERE base_contract_id=@doc",conn,tx);
            references.Parameters.AddWithValue("@doc",document);incoming=(long)references.ExecuteScalar()!;
        }
        tx.Commit();return new(basis,metadata,graph,cursor,journal,incoming);
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var baseline=Read(cs,nonce,pristine:true);
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,StartedUtc=DateTime.UtcNow});
        object? F(string name)=>Get(page,name);
        bool Failed()=>F("_serverConflict") is true||F("_saveError") is not null||F("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            F("_scopedContractHeaderOpening") is false&&!Failed();
        void Wait(string phase,Func<bool> until)
        {
            Program.PumpUntil(()=>Failed()||until(),phase);
            Need(!Failed()&&until(),phase+" failed; no replay");
        }
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)F(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        var session=(Guid)F("_scopedSession")!;
        var button=(Button)page.FindName("PhaseButton");
        var label=(TextBlock)page.FindName("PhaseButtonText");
        var keys=SqlServerWorkspace.KpWorkflowPhases.Keys.ToArray();
        int ItemIndex(string phase)
        {
            if(phase=="")return keys.Length;
            int index=Array.IndexOf(keys,phase);
            Need(index>=0,"unknown exact reviewed phase");
            return index;
        }
        string Label(string phase)
        {
            var number=phase==""?"?":(ItemIndex(phase)+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $"{number} · {SqlServerWorkspace.PhaseTitle(phase).Split(" · ")[0]}";
        }
        bool HeaderStartReady()=>F("_estimate") is EstimateDocument snapshot &&
            (bool)typeof(EstimateView).GetMethod("CanStartScopedContractHeader",Members)!.Invoke(page,[snapshot])!;
        bool? ActualCanExecute()=>button.Command is RoutedCommand command
            ? command.CanExecute(button.CommandParameter,button.CommandTarget??button) : null;
        void ObserveFrame(string transition,string phase)
        {
            Console.WriteLine($"KP_PHASE_FRAME_STATE transition={transition} phase=<{phase}> visible={button.IsVisible} enabled={button.IsEnabled} actual_label=<{label.Text}> expected_label=<{Label(phase)}> command_can={ActualCanExecute()} header_start={HeaderStartReady()} actual_ready={Ready()}");
        }
        void WaitActualPhaseReady(string transition,string phase)
        {
            ObserveFrame(transition+"_before",phase);
            try
            {
                // A settled native document can precede WPF's already queued
                // command requery. Pump that real route; never force IsEnabled,
                // invoke a private action, or manipulate the captured owner.
                Wait("actual naturally ready phase "+transition,()=>Ready()&&HeaderStartReady()&&
                    button.IsVisible&&button.IsEnabled&&ActualCanExecute()==true);
            }
            finally{ObserveFrame(transition+"_after",phase);}
            Need(button.IsVisible,"actual phase button not visible");
            Need(button.IsEnabled,"actual phase button not enabled");
            Need(ActualCanExecute()==true,"actual phase routed command unavailable");
            Need(HeaderStartReady(),"actual current scoped phase header not ready");
            Need(label.Text==Label(phase),"actual phase button text differs from exact native phase");
        }
        void Frame(string phase,long journal)
        {
            WaitActualPhaseReady("frame",phase);
            var a=Read(cs,nonce);
            Need(a.Journal==journal&&a.Basis.Controls!.KpPhase==phase&&
                a.Basis.Controls==(baseline.Basis.Controls! with {KpPhase=phase})&&a.Basis.Identity.SameNative(baseline.Basis.Identity)&&
                a.Basis.Row.Equals(baseline.Basis.Row)&&SqlLinkedFinancialGraph.Same(baseline.Graph,a.Graph)&&
                a.Metadata==(baseline.Metadata with {KpPhase=phase}),"native phase, collateral or unchanged graph mismatch");
            Need(F("_estimate") is EstimateDocument d&&d.ContractId==Document&&d.KpPhase==phase&&
                F("_doc") is DocRow m&&m.Id==Document&&m.KpPhase==phase&&
                F("_scopedCursor") is SqlWriteFeedCursor displayed&&displayed.IsSameCompletedCheckpoint(a.Cursor),
                "displayed phase/owner/checkpoint differs");
            ObserveFrame("after_native_frame",phase);
            Need(button.IsVisible,"actual phase button lost visibility");
            Need(button.IsEnabled,"actual phase button lost availability");
            Need(ActualCanExecute()==true&&HeaderStartReady(),"actual phase command owner changed");
            Need(label.Text==Label(phase),"actual phase button text differs");
        }
        bool menuFoundWhileHiddenPrewarm=false;
        ContextMenu Open(string current)
        {
            WaitActualPhaseReady("open",current);
            var visit=F("_scopedEstimateVisit");var shown=F("_estimate");var doc=F("_doc");var cursor=F("_scopedCursor");
            var nonceBefore=F("_scopedReadNonce");var sessionBefore=F("_scopedSession");
            var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("phase main owner missing");
            var status=(TextBlock)main.FindName("StatusText");
            string? last=null;var observations=new List<string>();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            bool Header(string method)=>shown is EstimateDocument&&
                (bool)typeof(EstimateView).GetMethod(method,Members)!.Invoke(page,[shown])!;
            void Observe(string transition)
            {
                string state=$"opening={F("_scopedContractHeaderOpening")} transfer={page.CanTransferDocument} "+
                    $"header_current={Header("ScopedContractHeaderCurrent")} lifecycle={Header("ScopedContractHeaderLifecycleCurrent")} "+
                    $"estimate_ready={Header("ScopedEstimateReady")} start={Header("CanStartScopedContractHeader")} "+
                    $"doc_same={ReferenceEquals(doc,F("_doc"))} estimate_same={ReferenceEquals(shown,F("_estimate"))} "+
                    $"cursor_same={ReferenceEquals(cursor,F("_scopedCursor"))} visit_same={Equals(visit,F("_scopedEstimateVisit"))} "+
                    $"nonce_same={Equals(nonceBefore,F("_scopedReadNonce"))} session_same={Equals(sessionBefore,F("_scopedSession"))} "+
                    $"same_main={ReferenceEquals(main,Window.GetWindow(page))} mounted={main.IsCurrentEstimatePage(Document,ObjectId,page)} "+
                    $"button_visible={button.IsVisible} button_enabled={button.IsEnabled} mode={F("_visibleEstimateMode")} "+
                    $"busy={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} recovery={page.HasCellRecovery} "+
                    $"nested_async={page.NestedCacheAsyncInProgress} nested={page.HasNestedCacheActivity} "+
                    $"materials_loading={F("_materialsLoading")} prewarm={F("_materialsLoadingAsPrewarm")} "+
                    $"prewarm_scheduled={F("_materialsPrewarmScheduled")} status=<{status.Text}> color={status.Foreground}";
                if(transition=="poll"&&state==last)return;
                last=state;observations.Add($"KP_PHASE_OPEN_STATE phase={transition} ms={watch.Elapsed.TotalMilliseconds:F3} {state}");
            }
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>Observe("poll");
            Observe("before_click");timer.Start();
            ContextMenu menu;
            try
            {
                menu=CostTabToolbarChecks.OpenMenu(button,()=>
                {
                    ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
                    Observe("after_click_return");
                });
                Observe("menu_found");
                menuFoundWhileHiddenPrewarm|=!page.CanTransferDocument&&F("_materialsLoading") is true&&
                    F("_materialsLoadingAsPrewarm") is true&&Header("ScopedContractHeaderCurrent");
            }
            finally
            {
                timer.Stop();Observe("final");
                foreach(var line in observations)Console.WriteLine(line);
            }
            var choices=menu.Items.OfType<MenuItem>().ToArray();
            var phases=SqlServerWorkspace.KpWorkflowPhases.ToArray();
            Need(phases.Length==5&&choices.Length==6&&menu.Items.OfType<Separator>().Count()==1,"phase menu choices incomplete");
            for(int i=0;i<5;i++)
                Need(Equals(choices[i].Header,$"{i+1}. {phases[i].Value}")&&choices[i].IsCheckable&&choices[i].IsEnabled&&
                    choices[i].IsChecked==(current==phases[i].Key),"incorrect phase choice/checked state");
            Need(Equals(choices[5].Header,"Этап не указан")&&choices[5].IsEnabled&&choices[5].IsCheckable&&
                choices[5].IsChecked==(current==""),"incorrect clear phase state");
            return menu;
        }
        void Choose(ContextMenu menu,int index)
        {
            var item=menu.Items.OfType<MenuItem>().ElementAt(index);
            menu.IsOpen=false;item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        Wait("initial header owner",Ready);
        Need(History().Length==0&&History(false).Length==0,"history not fresh");
        var initial=CurrentFixture.InitialPhase;
        var alternate=CurrentFixture.AlternatePhase;
        Need(initial!=alternate,"reviewed alternate phase must differ");
        Frame(initial,0);
        Open(initial).IsOpen=false; // actual dismissal, no click
        Wait("phase dismissal",Ready);Frame(initial,0);
        Choose(Open(initial),ItemIndex(initial)); // same visible phase, no write
        Wait("same phase no-op",Ready);Frame(initial,0);
        Need(History().Length==0&&History(false).Length==0,"no-op created own history");
        Console.WriteLine($"KP_PHASE_MENU_OPEN choices=5+clear checked_empty={initial.Length==0} checked_original=true dismiss_no_write=true same_no_write=true");

        var operations=new HashSet<Guid>();
        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,string before,string after)
        {
            var cmd=step.Command;
            Need(cmd.Adapter is Command {IsKpPhaseChange:true}&&operations.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,Document,"kp_phase")&&
                change.Expected.MatchesNative(before)&&change.Desired.MatchesNative(after),"wrong phase intent/owner");
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
            var basis=Command.ReadInSnapshot(conn,tx,Document,ObjectId,Epoch,default);
            Need(((Command)cmd.Adapter).MatchesReadback(basis,receipt)&&basis.Controls!.KpPhase==after,
                "phase native receipt readback mismatch");
            tx.Commit();
            Console.WriteLine($"KP_PHASE_RECEIPT operation={cmd.Intent.OperationId:D} before=<{before}> after=<{after}> native=true");
        }
        void Set(string before,string after,int item,int history,long journal)
        {
            Choose(Open(before),item);
            Need(label.Text==Label(after) &&
                F("_estimate") is EstimateDocument pending && pending.KpPhase==before && !button.IsEnabled,
                "phase should be visible before SQL without changing the displayed baseline");
            Wait("phase command and authoritative UI",()=>Ready()&&History().Length==history&&
                F("_estimate") is EstimateDocument d&&d.KpPhase==after);
            Frame(after,journal);Verify(History()[^1],before,after);
        }
        void Undo(string before,string after,int prior,long journal)
        {
            var undo=(Button)page.FindName("UndoButton");
            Need(undo.IsVisible&&undo.IsEnabled,"actual own Undo not enabled");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait("phase own Undo and authoritative UI",()=>Ready()&&History().Length==prior-1&&
                F("_estimate") is EstimateDocument d&&d.KpPhase==after);
            Frame(after,journal);Verify(History(false)[^1],before,after);
            Open(after).IsOpen=false; // checked current after each exact native inverse
            Wait("phase reopened",Ready);
        }
        Set(initial,alternate,ItemIndex(alternate),1,1);
        if(CurrentFixture.SingleRoundtrip)
        {
            Undo(alternate,initial,1,2);
            Need(operations.Count==2&&History().Length==0&&History(false).Length==1,"wrong phase receipt/own history count");
            Frame(initial,2);
            Console.WriteLine($"KP_PHASE_MENU PASS: actual phase {initial}->{alternate}, synchronous preview/disabled, own inverse, exact two receipts, native original and full other graph restored.");
        }
        else
        {
            Set(alternate,initial,ItemIndex(initial),2,2);
            Undo(initial,alternate,2,3);
            Undo(alternate,initial,1,4);
            Need(operations.Count==4&&History().Length==0&&History(false).Length==2,"wrong phase receipt/own history count");
            Frame(initial,4);
            Console.WriteLine("KP_PHASE_MENU PASS: five phases and clear, current selection, no-op/dismiss journal0, select/clear/Undo/Undo exact four receipts, native original NONNULL empty and full other graph restored.");
        }
        Console.WriteLine($"KP_PHASE_MENU_OVERLAP actual_menu_found_while_hidden_materials_prewarm={menuFoundWhileHiddenPrewarm}");
        return 0;
    }
}
