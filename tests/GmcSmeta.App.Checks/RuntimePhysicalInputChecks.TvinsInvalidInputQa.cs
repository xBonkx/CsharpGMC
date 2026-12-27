using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A rejected real numeric editor must not create a native receipt. Only the
// user's actual routed Escape may dismiss its draft before the next editor.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string TwinInvalidFlag="GMC_INPUT_TWIN_INVALID";
    private const string InvalidDb="GmcSmetaPilot_TxMeasure_20261228InvalidInput2",InvalidDeployment="9114f2254ee4440f9d26eb017198426e";
    private static readonly Guid InvalidGuid=new("0e618918-f90b-475d-89c1-9d88bb6a2f01"),InvalidEpoch=new("a03bcf80-104f-4ca5-a30f-9c6ebc020c88");
    private const int InvalidDocument=20066;
    private const long InvalidA=58123,InvalidB=57967,InvalidControl=81191;
    private static string InvalidMarker=>Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-Invalid-"+InvalidGuid.ToString("N")+".once");
    internal static bool TwinInvalidRequested=>Environment.GetEnvironmentVariable(TwinInvalidFlag)=="1";

    internal static void RequireTwinInvalidTarget(SqlConnectionStringBuilder target,Guid guid,string deployment,Guid epoch,int document)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",TwinInvalidFlag};
        if(!TwinInvalidRequested||InvalidGuid==Guid.Empty||Env("GMC_INPUT_DISPOSABLE_COPY")!="YES"||Env("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1"||
            target.InitialCatalog!=InvalidDb||target.DataSource!="localhost"||!target.IntegratedSecurity||target.TrustServerCertificate||
            guid!=InvalidGuid||deployment!=InvalidDeployment||epoch!=InvalidEpoch||document!=InvalidDocument||File.Exists(InvalidMarker)||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&!string.IsNullOrEmpty(Env(k))))
            throw new InvalidOperationException("TWIN_INVALID refused: exact fresh isolated InvalidInput2 required; never replay.");
    }

    internal static int RunTwinInvalid(EstimateView page,string cs,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        RequireTwinInvalidTarget(new SqlConnectionStringBuilder(cs),Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),document);
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TWIN_INVALID "+why+" no_replay=true");}
        const string invalid="12,,3",valid="8888";
        Need(NumberText.Parse(invalid) is null&&NumberText.Parse(valid)==8888m,"exact malformed/ordinary numeric inputs required");
        Need(SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned runtime admission missing");
        _=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,InvalidDb,InvalidGuid,InvalidEpoch,document:InvalidDocument,objectId:10016,positions:1248);
        object? S(string key)=>Member(page,key);
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||S("_scopedQueue") is ContractCellSaveQueue q&&q.Blocked;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Pending()=>page.HasUnsettledCacheWrites||S("_scopedWritePending") is true||S("_saveAwaitingReadback") is true||S("_inputReadback") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        string State()=> $"unsafe={Unsafe()} pending={Pending()} idle={Idle()} reader={S("_inputReadback") is not null} undo={History().Length} recovery={page.HasCellRecovery}";
        void Wait(string phase,Func<bool> until){Program.PumpUntil(()=>Unsafe()||until(),phase);Need(!Unsafe()&&until(),phase+" "+State());}
        Wait("opening native owner idle",Idle);
        var session=(Guid)S("_scopedSession")!;
        var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        Need(session!=Guid.Empty&&!page.HasCellRecovery&&History().Length==0&&History(false).Length==0&&Equals(S("_visibleEstimateMode"),"estimate")&&identity is not null,"fresh mounted owner missing");
        long[] ids=[InvalidA,InvalidB,InvalidControl];
        (SqlFinancialGraphOriginal Graph,SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,int Clients) Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==InvalidEpoch&&!checkpoint.Cursor.IsPartial&&
                graph.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                graph.Identity.ProtocolEpoch==InvalidEpoch&&!graph.Graph.HasOtherContract&&graph.Graph.Cells.Count==16599,"exact native Twin owner missing");
            using var count=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",conn,tx);
            using var r=count.ExecuteReader();Need(r.Read(),"native journal absent");
            long journal=r.GetInt64(0),applied=r.GetInt64(1);int unique=r.GetInt32(2),clients=r.GetInt32(3);r.Close();
            using var check=new SqlCommand("""
                SELECT p.id,pr.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.procurement pr ON pr.position_id=p.id
                WHERE sy.contract_id=@doc AND p.id IN(@a,@b,@control) AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                AND pr.cost_price IS NULL AND pr.supplier_id>0 AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)
                ORDER BY p.id;
                """,conn,tx);
            check.Parameters.AddWithValue("@doc",document);check.Parameters.AddWithValue("@a",InvalidA);check.Parameters.AddWithValue("@b",InvalidB);check.Parameters.AddWithValue("@control",InvalidControl);
            var found=new Dictionary<long,long>();using(var cr=check.ExecuteReader())while(cr.Read())found.Add(SqlInteger.ReadInt64(cr,0),SqlInteger.ReadInt64(cr,1));
            Need(found.Count==ids.Length&&found[InvalidA]==4231&&found[InvalidControl]==4618,"exact retained procurement and actual NULL facts missing");
            tx.Commit();return(graph,checkpoint.Cursor,journal,applied,unique,clients);
        }
        var opening=Read();var graph=opening.Graph.Graph;var raw=ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
        var procurement=ClickCommitProcurement(cs,nonce,document,ids);
        Need(opening.Journal==0&&opening.Applied==0&&opening.Unique==0&&opening.Clients==0&&identity!.Rows.Count==1248&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
            ids.All(id=>identity.Rows[id] is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&!identity.HasChildren(id)&&Equals(raw[(id,"formulas")],"{}"))&&
            SqlWriteValue.From(raw[(InvalidA,"price")]).MatchesNative(6690d)&&SqlWriteValue.From(raw[(InvalidB,"price")]).MatchesNative(2380d)&&
            SqlWriteValue.From(raw[(InvalidControl,"price")]).MatchesNative(18180d)&&procurement.Length==ids.Length,"exact pristine ordinary root preimages missing");
        var target=new SqlWriteTarget(SqlWriteEntity.Position,InvalidB,"price");var mapTarget=new SqlWriteTarget(SqlWriteEntity.Position,InvalidB,"formulas");
        var logicalTarget=new SqlWriteTarget(SqlWriteEntity.Position,InvalidB,"formula_price");
        var old=SqlWriteValue.From(raw[(InvalidB,"price")]);var next=SqlWriteValue.From(8888d);var map=SqlWriteValue.From(raw[(InvalidB,"formulas")]);
        var ops=new HashSet<Guid>();

        void NativeImage(bool changed,long journal)
        {
            var now=Read();var actual=ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
            Need(now.Journal==journal&&now.Applied==journal&&now.Unique==journal&&now.Clients==(journal==0?0:1)&&
                now.Graph.Graph.OwnerId==graph.OwnerId&&now.Graph.Graph.Cells.Count==graph.Cells.Count&&
                graph.Cells.All(p=>now.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(changed&&p.Key==target?next:p.Value))&&
                raw.Count==actual.Count&&raw.All(p=>actual.TryGetValue(p.Key,out var observed)&&(changed&&p.Key==(InvalidB,"price")?next:SqlWriteValue.From(p.Value)).MatchesNative(observed))&&
                SameClickProcurement(procurement,ClickCommitProcurement(cs,nonce,document,ids))&&S("_scopedCursor") is SqlWriteFeedCursor current&&current.IsSameCompletedCheckpoint(now.Cursor),
                "native graph/receipt counter or procurement/control changed");
            Console.WriteLine($"TWIN_INVALID_NATIVE journal={journal} invalid_original_exact=true graph_exact={graph.Cells.Count} procurement_exact=true cursor={now.Cursor.Version}");
        }
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool forward)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            Need(SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&!step.Result.AlreadyRecorded&&receipt is not null&&ops.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes.Count(c=>c.Target==target)==1&&cmd.Intent.Changes.Single(c=>c.Target==target) is {} scalar&&
                scalar.Expected.Equals(forward?old:next)&&scalar.Desired.Equals(forward?next:old)&&
                cmd.Intent.Changes.All(c=>c.Target==target||c.Target==mapTarget&&c.Expected.Equals(map)&&c.Desired.Equals(map)||
                    c.Target==logicalTarget&&c.Expected.Equals(SqlFormulaKeyEvidence.Read(map,"price"))&&c.Desired.Equals(c.Expected))&&
                cmd.Intent.Changes.Count(c=>c.Target==mapTarget||c.Target==logicalTarget)<=1&&
                receipt.Changes.SequenceEqual(cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))),"exact owned legitimate scalar receipt missing");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,cmd.Intent,step.Result);
        }
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var price=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
            (RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)=="price"||RuntimeInputBurstChecks.NativeField("Estimate",c.Header?.ToString()??"")=="price"));
        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==id);
        bool Paint(bool changed)
        {
            bool Exact(long id,SqlWriteValue value)
            {
                var row=Row(id);
                return value.Value is double d&&MatchesText("price",Displayed(row,"price"),d.ToString("R",CultureInfo.InvariantCulture))&&
                    row.DisplayAmountText==EstimateVisualPolicy.AmountText(Money.Amount(row.Source.Qty,Money.FromDouble(d)));
            }
            return Exact(InvalidA,SqlWriteValue.From(raw[(InvalidA,"price")]))&&Exact(InvalidB,changed?next:old)&&Exact(InvalidControl,SqlWriteValue.From(raw[(InvalidControl,"price")]));
        }
        TextBox? Editor()=>GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
        TextBox? Open(long id,string input,string phase,out bool exactComposition)
        {
            exactComposition=false;var row=Row(id);var clock=Stopwatch.StartNew();
            grid.ScrollIntoView(row,price);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,price);
            Need(cell is not null,"actual editor cell not realized");
            GridEditingChecks.Click(cell!,1);
            if(!ReferenceEquals(grid.CurrentCell.Item,row)||!ReferenceEquals(grid.CurrentCell.Column,price)||!cell!.IsKeyboardFocusWithin||cell.IsEditing||Editor() is not null)
            {Console.WriteLine($"TWIN_INVALID_EDITOR phase={phase} ready=false reason=selection_focus {State()}");return null;}
            DataGridBeginningEditEventArgs? begun=null;
            void Observe(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,price))begun=e;}
            grid.BeginningEdit+=Observe;
            TextCompositionEventArgs first;
            try{first=GridEditingChecks.TypeAtCell(cell,input[..1]);}finally{grid.BeginningEdit-=Observe;}
            var editor=Editor();
            bool ready=first.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input[..1]&&
                ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,price);
            Console.WriteLine($"TWIN_INVALID_EDITOR phase={phase} ready={ready} beginning_seen={begun is not null} canceled={begun?.Cancel} next_ms={clock.Elapsed.TotalMilliseconds:F2} {State()}");
            if(!ready)return null;
            if(input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
            Need(ReferenceEquals(editor,Editor())&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,price),"actual composed editor owner lost");
            exactComposition=editor!.Text==input;
            Console.WriteLine($"TWIN_INVALID_COMPOSITION phase={phase} requested={input} exact_raw={exactComposition}");
            return editor;
        }
        (int Commits,bool Canceled,double Ms) Enter(long id)
        {
            var row=Row(id);int commits=0;bool canceled=false;
            void Observe(object? _,DataGridCellEditEndingEventArgs e)
            {
                if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,price)&&e.EditAction==DataGridEditAction.Commit){commits++;canceled|=e.Cancel;}
            }
            grid.CellEditEnding+=Observe;var clock=Stopwatch.StartNew();
            try{ScopedEnterHarness.Enter(grid);}finally{grid.CellEditEnding-=Observe;}
            return(commits,canceled,clock.Elapsed.TotalMilliseconds);
        }
        Need(Paint(false),"initial actual displayed root/control values differ");
        using(var marker=new FileStream(InvalidMarker,FileMode.CreateNew,FileAccess.Write))
            System.Text.Json.JsonSerializer.Serialize(marker,new{InvalidDb,InvalidGuid,InvalidDeployment,InvalidEpoch,InvalidDocument,ids,StartedUtc=DateTime.UtcNow});
        Window.GetWindow(page)!.Activate();
        var malformed=Open(InvalidA,invalid,"malformed_idle",out bool malformedExact);
        if(malformed is null){NativeImage(false,0);return 1;}
        var retainedInput=malformed.Text;
        // If the editor itself filtered malformed text, do not submit its
        // potentially valid remainder. Record the prevention separately.
        var entered=malformedExact?Enter(InvalidA):(Commits:0,Canceled:false,Ms:double.NaN);
        bool immediateRetained=ReferenceEquals(malformed,Editor())&&malformed.Text==retainedInput;
        bool immediateRefusal=immediateRetained&&!Pending()&&History().Length==0&&(!malformedExact||entered.Commits==1&&entered.Canceled);
        Console.WriteLine($"TWIN_INVALID_ENTER raw={invalid} attempted={malformedExact} commits={entered.Commits} canceled={entered.Canceled} retained={immediateRetained} refused_before_admission={immediateRefusal} enter_ms={entered.Ms:F2} {State()}");
        if(!Idle()||Pending())Program.PumpUntil(()=>Unsafe()||Idle()&&!Pending(),"natural invalid outcome, without retry");
        if(S("_scopedUnresolved") is not null||Pending())
        {Console.WriteLine($"TWIN_INVALID_STOP reason=unsettled_unknown no_replay=true {State()}");return 1;}
        NativeImage(false,0);
        bool retained=ReferenceEquals(malformed,Editor())&&malformed.Text==retainedInput;
        bool refusal=immediateRefusal&&History().Length==0&&History(false).Length==0&&retained;
        Console.WriteLine($"TWIN_INVALID_REFUSAL native_j0=true retained={retained} validation_refused={malformedExact&&refusal} input_prevented={!malformedExact} {State()}");
        if(Unsafe()||page.HasCellRecovery||!retained||!refusal)
        {
            // A closed editor or a preserved recovery draft is itself a
            // diagnostic failure for this scenario. Never clear or replay it.
            Console.WriteLine($"TWIN_INVALID_STOP reason=malformed_draft_not_safely_escapable native_j0=true no_replay=true {State()}");
            return 1;
        }
        var source=PresentationSource.FromVisual(malformed)??throw new InvalidOperationException("invalid editor no longer mounted");
        int cancels=0;var escapeRow=Row(InvalidA);
        void ObserveEscape(object? _,DataGridCellEditEndingEventArgs e)
        {if(ReferenceEquals(e.Row.Item,escapeRow)&&ReferenceEquals(e.Column,price)&&e.EditAction==DataGridEditAction.Cancel)cancels++;}
        grid.CellEditEnding+=ObserveEscape;
        try
        {
            var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
            malformed.RaiseEvent(key);if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;malformed.RaiseEvent(key);}
        }
        finally{grid.CellEditEnding-=ObserveEscape;}
        bool escaped=Editor() is null&&!page.HasCellRecovery&&!Unsafe()&&!Pending()&&History().Length==0&&Paint(false);
        Console.WriteLine($"TWIN_INVALID_ESCAPE escaped={escaped} cancel_events={cancels} row_pending={GridEditInteraction.HasPendingEdit(grid)} {State()}");
        if(!escaped){NativeImage(false,0);return 1;}

        // No SQL reader, extra dispatcher pump, forced row finish or retry
        // between the actual Escape and the next distinct user-like editor.
        var legitimate=Open(InvalidB,valid,"next_after_escape",out bool legitimateExact);
        if(legitimate is null||!legitimateExact){NativeImage(false,0);return 1;}
        var nextEnter=Enter(InvalidB);bool nextClosed=Editor() is null;bool nextImmediate=nextClosed&&Paint(true);
        Console.WriteLine($"TWIN_INVALID_NEXT commits={nextEnter.Commits} canceled={nextEnter.Canceled} closed={nextClosed} immediate={nextImmediate} enter_ms={nextEnter.Ms:F2} {State()}");
        if(!Idle()||Pending())Program.PumpUntil(()=>Unsafe()||Idle()&&!Pending(),"ordinary legitimate outcome");
        if(Unsafe()||page.HasCellRecovery||Pending())return 1;
        var confirmed=History();Need(confirmed.Length<=1&&History(false).Length==0,"unexpected own history");
        if(confirmed.Length==0){NativeImage(false,0);return 1;}
        Receipt(confirmed[0],true);NativeImage(true,1);bool terminal=Paint(true);
        if(Editor() is not null)return 1; // do not discard an unexpected draft to make Undo pass
        CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
        Wait("actual own legitimate Undo",()=>Idle()&&History().Length==0&&History(false).Length==1);
        Receipt(History(false)[^1],false);NativeImage(false,2);bool restored=Paint(false);
        bool pass=malformedExact&&refusal&&nextEnter.Commits==1&&!nextEnter.Canceled&&nextImmediate&&terminal&&restored&&ops.Count==2;
        Console.WriteLine($"TWIN_INVALID_TERMINAL rejected_j0={malformedExact&&refusal} input_prevented={!malformedExact} actual_escape={escaped} next_admitted=true immediate={nextImmediate} terminal_visible={terminal} native_restore=true ui_restore={restored} exact_own_receipts={ops.Count} pass={pass} no_replay=true");
        return pass?0:1;
    }
}
