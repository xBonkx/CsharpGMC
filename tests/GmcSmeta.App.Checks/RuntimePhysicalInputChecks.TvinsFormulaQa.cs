using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real idle formula followed immediately by a distinct physical root edit.
// This diagnostic neither holds SQL nor supplies an admission or retries an input.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string TwinFormulaFlag="GMC_INPUT_TWIN_FORMULA_PAIR";
    private const string FormulaDb="GmcSmetaPilot_TxMeasure_20261228Formula1",FormulaDeployment="41d2ad7501dd45b299dac55cc5b76a0b";
    private static readonly Guid FormulaGuid=new("bd659424-e773-4397-898d-421aaaaf9af1"),FormulaEpoch=new("9f115c54-6f06-4a35-ac57-bafb10edba72");
    private const int FormulaDocument=20066;
    private const long FormulaA=58123,FormulaB=57967,FormulaControl=81191;
    private static string FormulaMarker=>Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-Formula-"+FormulaGuid.ToString("N")+".once");
    internal static bool TwinFormulaRequested=>Environment.GetEnvironmentVariable(TwinFormulaFlag)=="1";
    internal static void RequireTwinFormulaTarget(SqlConnectionStringBuilder target,Guid guid,string deployment,Guid epoch,int document)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",TwinFormulaFlag,"GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        if(!TwinFormulaRequested||Env("GMC_INPUT_DISPOSABLE_COPY")!="YES"||Env("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1"||
            target.InitialCatalog!=FormulaDb||target.DataSource!="localhost"||!target.IntegratedSecurity||target.TrustServerCertificate||
            guid!=FormulaGuid||deployment!=FormulaDeployment||epoch!=FormulaEpoch||document!=FormulaDocument||File.Exists(FormulaMarker)||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&!string.IsNullOrEmpty(Env(k))))
            throw new InvalidOperationException("TWIN_FORMULA refused: exact fresh isolated Formula1 required; never replay.");
    }

    internal static int RunTwinFormula(EstimateView page,string cs,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        RequireTwinFormulaTarget(new SqlConnectionStringBuilder(cs),Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),document);
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TWIN_FORMULA "+why+" no_replay=true");}
        Need(SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned runtime admission missing");
        _=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,FormulaDb,FormulaGuid,FormulaEpoch,document:FormulaDocument,objectId:10016,positions:1248);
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
        long[] ids=[FormulaA,FormulaB,FormulaControl];
        (SqlFinancialGraphOriginal Graph,SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,int Clients) Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==FormulaEpoch&&!checkpoint.Cursor.IsPartial&&
                graph.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                graph.Identity.ProtocolEpoch==FormulaEpoch&&!graph.Graph.HasOtherContract,"exact native Twin owner missing");
            using var count=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",conn,tx);
            using var r=count.ExecuteReader();Need(r.Read(),"native journal absent");
            long journal=r.GetInt64(0),applied=r.GetInt64(1);int unique=r.GetInt32(2),clients=r.GetInt32(3);r.Close();
            // Every selected row is the reviewed ordinary existing procurement,
            // not an invoice amount disguised as the estimate price.
            using var check=new SqlCommand("""
                SELECT p.id,pr.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.procurement pr ON pr.position_id=p.id
                WHERE sy.contract_id=@doc AND p.id IN(@a,@b,@control) AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                AND pr.cost_price IS NULL AND pr.supplier_id>0 AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)
                ORDER BY p.id;
                """,conn,tx);check.Parameters.AddWithValue("@doc",document);check.Parameters.AddWithValue("@a",FormulaA);check.Parameters.AddWithValue("@b",FormulaB);check.Parameters.AddWithValue("@control",FormulaControl);
            var found=new Dictionary<long,long>();using(var cr=check.ExecuteReader())while(cr.Read())found.Add(SqlInteger.ReadInt64(cr,0),SqlInteger.ReadInt64(cr,1));
            Need(found.Count==ids.Length&&found[FormulaA]==4231&&found[FormulaControl]==4618,"exact one retained procurement and actual NULL facts missing");
            tx.Commit();return(graph,checkpoint.Cursor,journal,applied,unique,clients);
        }
        var opening=Read();var graph=opening.Graph.Graph;var raw=ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
        var procurement=ClickCommitProcurement(cs,nonce,document,ids);
        Need(opening.Journal==0&&opening.Applied==0&&opening.Unique==0&&opening.Clients==0&&identity!.Rows.Count==1248&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
            ids.All(id=>identity.Rows[id] is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&!identity.HasChildren(id)&&Equals(raw[(id,"formulas")],"{}"))&&
            SqlWriteValue.From(raw[(FormulaA,"price")]).MatchesNative(6690d)&&SqlWriteValue.From(raw[(FormulaB,"price")]).MatchesNative(2380d)&&procurement.Length==ids.Length,
            "exact pristine ordinary B1 root preimages missing");
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var price=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
            (RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)=="price"||RuntimeInputBurstChecks.NativeField("Estimate",c.Header?.ToString()??"")=="price"));
        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==id);
        var first=new Sample(new(1,"price",FormulaA,true)){Input="=7777+0"};var second=new Sample(new(2,"price",FormulaB,true)){Input="8888"};
        var aMap=SqlWriteValue.From(raw[(FormulaA,"formulas")]);var bMap=SqlWriteValue.From(raw[(FormulaB,"formulas")]);
        var aOldKey=SqlFormulaKeyEvidence.Read(aMap,"price");var aNewKey=SqlFormulaKeyEvidence.FromInput("price",first.Input);
        var aNewMap=SqlFormulaKeyEvidence.Patch(aMap,"price",aOldKey,aNewKey);
        Need(aOldKey.Value is null&&aNewKey.Value is string&&SqlFormulaKeyEvidence.Patch(aNewMap,"price",aNewKey,aOldKey).Equals(aMap),"exact reversible formula map missing");
        var aTarget=new SqlWriteTarget(SqlWriteEntity.Position,FormulaA,"price");var bTarget=new SqlWriteTarget(SqlWriteEntity.Position,FormulaB,"price");
        var aFormula=new SqlWriteTarget(SqlWriteEntity.Position,FormulaA,"formulas");var bFormula=new SqlWriteTarget(SqlWriteEntity.Position,FormulaB,"formulas");
        var aOld=SqlWriteValue.From(raw[(FormulaA,"price")]);var bOld=SqlWriteValue.From(raw[(FormulaB,"price")]);
        var aNew=SqlWriteValue.From((double)NumberText.Parse(first.Input)!.Value);var bNew=SqlWriteValue.From((double)NumberText.Parse(second.Input)!.Value);
        var values=new Dictionary<SqlWriteTarget,SqlWriteValue>{{aTarget,aOld},{bTarget,bOld},{aFormula,aMap},{bFormula,bMap}};
        var ops=new HashSet<Guid>();
        void NativeImage(long journal)
        {
            var now=Read();var actual=ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
            Need(now.Journal==journal&&now.Applied==journal&&now.Unique==journal&&now.Clients==(journal==0?0:1)&&
                now.Graph.Graph.OwnerId==graph.OwnerId&&now.Graph.Graph.Cells.Count==graph.Cells.Count&&
                graph.Cells.All(p=>now.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(values.GetValueOrDefault(p.Key,p.Value)))&&
                raw.Count==actual.Count&&raw.All(p=>actual.TryGetValue(p.Key,out var observed)&&values.GetValueOrDefault(new(SqlWriteEntity.Position,p.Key.Id,p.Key.Field),SqlWriteValue.From(p.Value)).MatchesNative(observed))&&
                SameClickProcurement(procurement,ClickCommitProcurement(cs,nonce,document,ids))&&S("_scopedCursor") is SqlWriteFeedCursor current&&current.IsSameCompletedCheckpoint(now.Cursor),
                "native graph/formula/price/receipt counter or procurement/control changed");
            Console.WriteLine($"TWIN_FORMULA_NATIVE journal={journal} formula_exact=true graph_exact={graph.Cells.Count} procurement_exact=true cursor={now.Cursor.Version}");
        }
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool forA,bool forward)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;var target=forA?aTarget:bTarget;var mapTarget=forA?aFormula:bFormula;
            var desired=forA?(forward?aNew:aOld):(forward?bNew:bOld);var map=forA?(forward?aNewMap:aMap):bMap;
            var logicalTarget=new SqlWriteTarget(SqlWriteEntity.Position,target.Id,"formula_price");
            Need(SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&!step.Result.AlreadyRecorded&&receipt is not null&&ops.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes.Count(c=>c.Target==target)==1&&cmd.Intent.Changes.Single(c=>c.Target==target) is {} scalar&&
                scalar.Expected.Equals(values[target])&&scalar.Desired.Equals(desired)&&
                cmd.Intent.Changes.All(c=>c.Target==target||c.Target==mapTarget&&c.Expected.Equals(values[mapTarget])&&c.Desired.Equals(map)||
                    c.Target==logicalTarget&&c.Expected.Equals(SqlFormulaKeyEvidence.Read(values[mapTarget],"price"))&&c.Desired.Equals(SqlFormulaKeyEvidence.Read(map,"price")))&&
                cmd.Intent.Changes.Count(c=>c.Target==mapTarget||c.Target==logicalTarget)<=1&&
                (!forA||cmd.Intent.Changes.Any(c=>c.Target==mapTarget||c.Target==logicalTarget))&&
                receipt.Changes.SequenceEqual(cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))),"exact owned scalar/formula receipt missing");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,cmd.Intent,step.Result);
            values[target]=desired;values[mapTarget]=map;
        }
        var rowA=Row(FormulaA);var rowB=Row(FormulaB);var controlRow=Row(FormulaControl);
        bool PaintRows(EditableEstimateRow a,EditableEstimateRow b,EditableEstimateRow control,bool aChanged,bool bChanged)
        {
            bool Exact(EditableEstimateRow row,SqlWriteValue value)=>value.Value is double d&&
                MatchesText("price",Displayed(row,"price"),d.ToString("R",CultureInfo.InvariantCulture))&&
                row.DisplayAmountText==EstimateVisualPolicy.AmountText(Money.Amount(row.Source.Qty,Money.FromDouble(d)));
            return Exact(a,aChanged?aNew:aOld)&&Exact(b,bChanged?bNew:bOld)&&MatchesText("price",Displayed(control,"price"),Convert.ToString(raw[(FormulaControl,"price")],CultureInfo.InvariantCulture)!);
        }
        bool Paint(bool aChanged,bool bChanged)=>PaintRows(Row(FormulaA),Row(FormulaB),Row(FormulaControl),aChanged,bChanged);
        Need(Paint(false,false),"initial actual displayed root/control values differ");
        using(var marker=new FileStream(FormulaMarker,FileMode.CreateNew,FileAccess.Write))System.Text.Json.JsonSerializer.Serialize(marker,new{FormulaDb,FormulaGuid,FormulaDeployment,FormulaEpoch,FormulaDocument,FormulaA,FormulaB,StartedUtc=DateTime.UtcNow});
        Window.GetWindow(page)!.Activate();
        bool initialIdle=Idle()&&!Pending();var timer=Stopwatch.StartNew();
        bool firstGesture=Gesture(grid,rowA,price,first,()=>Console.WriteLine($"TWIN_FORMULA_EDITOR phase=A idle_offer={initialIdle} {State()}"),enterStarting:()=>{});
        var nextClock=Stopwatch.StartNew();
        bool pendingAtOffer=Pending(),firstPaint=PaintRows(rowA,rowB,controlRow,true,false);int historyAtOffer=History().Length;
        string firstLog=$"TWIN_FORMULA_FIRST gesture={firstGesture} ready={first.Ready} commits={first.CommitEvents} reason={first.Reason} immediate_pair={firstPaint} enter_ms={first.EnterMs:F2} elapsed_ms={timer.Elapsed.TotalMilliseconds:F2} {State()}";
        bool secondGesture=false,pendingAtEditor=false,beforeAckEditor=false,secondAttempted=false;double nextMs=double.NaN;
        if(first.Ready&&first.CommitEvents==1&&!Unsafe()&&!page.HasCellRecovery&&GridEditInteraction.EditingCellContent(grid) is null)
        {
            // No SQL read, dispatcher pump or ACK wait between the gestures.
            secondAttempted=true;
            secondGesture=Gesture(grid,rowB,price,second,()=>{nextMs=nextClock.Elapsed.TotalMilliseconds;pendingAtEditor=Pending();beforeAckEditor=History().Length==0;
                Console.WriteLine($"TWIN_FORMULA_EDITOR phase=B pending_at_offer={pendingAtOffer} pending_at_editor={pendingAtEditor} before_ack_editor={beforeAckEditor} next_ms={nextMs:F2} {State()}");},enterStarting:()=>{});
        }
        bool pairPaint=PaintRows(rowA,rowB,controlRow,true,true);
        Console.WriteLine(firstLog);
        Console.WriteLine($"TWIN_FORMULA_SECOND attempted={secondAttempted} gesture={secondGesture} ready={second.Ready} commits={second.CommitEvents} reason={second.Reason} pending_at_offer={pendingAtOffer} history_at_offer={historyAtOffer} pending_at_editor={pendingAtEditor} before_ack={beforeAckEditor} immediate_pair={pairPaint} enter_ms={second.EnterMs:F2} {State()}");
        Wait("settled actual formula series",Idle);
        var confirmed=History();Need(confirmed.Length<=2&&History(false).Length==0,"unexpected own receipt count");
        bool aConfirmed=false,bConfirmed=false;var order=new List<bool>();
        foreach(var step in confirmed)
        {
            bool forA=step.Command.Intent.Changes.Any(c=>c.Target==aTarget);
            Need(forA?!aConfirmed:!bConfirmed,"duplicate own operation");
            Receipt(step,forA,true);if(forA)aConfirmed=true;else bConfirmed=true;order.Add(forA);
        }
        NativeImage(confirmed.Length);bool forwardPaint=Paint(aConfirmed,bConfirmed);
        Console.WriteLine($"TWIN_FORMULA_FORWARD formula_admitted={aConfirmed} next_admitted={bConfirmed} terminal_visible={forwardPaint} first_gesture_ok={firstGesture} second_gesture_ok={secondGesture} pending_at_offer={pendingAtOffer} pending_at_editor={pendingAtEditor} before_ack={beforeAckEditor} recovery={page.HasCellRecovery}");
        // If a definite refusal preserved a draft, retain it and stop; never
        // discard it merely to force Undo or claim the next editor worked.
        if(page.HasCellRecovery)return 1;
        int journal=confirmed.Length;bool restored=true;
        for(int i=order.Count-1;i>=0;i--)
        {
            bool forA=order[i];CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
            Wait("actual own formula pair Undo",()=>Idle()&&History().Length==i&&History(false).Length==order.Count-i);
            Receipt(History(false)[^1],forA,false);if(forA)aConfirmed=false;else bConfirmed=false;
            NativeImage(++journal);restored&=Paint(aConfirmed,bConfirmed);
        }
        bool exactPair=confirmed.Length==2&&order.SequenceEqual([true,false]);
        Console.WriteLine($"TWIN_FORMULA_TERMINAL confirmed={confirmed.Length} own_receipts={ops.Count} formula_pair_exact={exactPair} first_immediate={firstPaint} pair_immediate={pairPaint} terminal_visible={forwardPaint} native_restore=true ui_restore={restored} next_before_ack={beforeAckEditor} next_pending={pendingAtEditor} no_replay=true");
        return exactPair&&firstGesture&&secondGesture&&firstPaint&&pairPaint&&forwardPaint&&restored&&pendingAtOffer&&pendingAtEditor&&beforeAckEditor&&ops.Count==4?0:1;
    }
}