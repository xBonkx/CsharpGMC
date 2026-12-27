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
    private const int InvalidDocument=20066;
    private const long InvalidA=58123,InvalidQty=57957,InvalidControl=81191;
    private sealed record InvalidTarget(string Tab,string Db,Guid Guid,string Deployment,Guid Epoch)
    {
        internal string Marker=>Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-Invalid-"+Guid.ToString("N")+".once");
        internal string Mode=>Tab.ToLowerInvariant();
        internal long B=>Tab=="Estimate"?57967:57973;
    }
    private static InvalidTarget? InvalidFixture()=>Environment.GetEnvironmentVariable(TwinInvalidFlag) switch
    {
        "1"=>new("Estimate","GmcSmetaPilot_TxMeasure_20261228InvalidInput2",new("0e618918-f90b-475d-89c1-9d88bb6a2f01"),"9114f2254ee4440f9d26eb017198426e",new("a03bcf80-104f-4ca5-a30f-9c6ebc020c88")),
        "2"=>new("Materials","GmcSmetaPilot_TxMeasure_20261228InvalidMaterials2",new("35559eae-d3ef-4586-9850-c2b59c84e6e9"),"1b794f2ec68f4ac1ad576ca3da9925ed",new("221591e2-0e71-4e64-a163-0c3af5546a8b")),
        "3"=>new("Summary","GmcSmetaPilot_TxMeasure_20261228InvalidSummary2",new("1e118c84-cac3-4c36-ba3a-61b38e50d1d3"),"2dfbb698f8f949d1845e09a8bc6c997c",new("c5a6d6c5-b748-4881-8786-78c14fbf8bef")),
        _=>null
    };
    internal static bool TwinInvalidRequested=>InvalidFixture() is not null;

    internal static void RequireTwinInvalidTarget(SqlConnectionStringBuilder target,Guid guid,string deployment,Guid epoch,int document)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",TwinInvalidFlag};
        if(InvalidFixture() is not {} fixture||Env("GMC_INPUT_DISPOSABLE_COPY")!="YES"||Env("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1"||
            target.InitialCatalog!=fixture.Db||target.DataSource!="localhost"||!target.IntegratedSecurity||target.TrustServerCertificate||
            guid!=fixture.Guid||deployment!=fixture.Deployment||epoch!=fixture.Epoch||document!=InvalidDocument||File.Exists(fixture.Marker)||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&!string.IsNullOrEmpty(Env(k))))
            throw new InvalidOperationException("TWIN_INVALID refused: exact fresh isolated invalid-input fixture for selected tab required; never replay.");
    }

    internal static int RunTwinInvalid(EstimateView page,string cs,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        RequireTwinInvalidTarget(new SqlConnectionStringBuilder(cs),Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),document);
        var fixture=InvalidFixture()!;
        long b=fixture.B;
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TWIN_INVALID "+fixture.Tab+" "+why+" no_replay=true");}
        const string invalid="12,,3",valid="8888";
        Need(NumberText.Parse(invalid) is null&&NumberText.Parse(valid)==8888m,"exact malformed/ordinary numeric inputs required");
        Need(SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned runtime admission missing");
        _=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,fixture.Db,fixture.Guid,fixture.Epoch,document:InvalidDocument,objectId:10016,positions:1248);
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
        long[] ids=fixture.Tab=="Estimate"?[InvalidA,b,InvalidControl]:[InvalidA,b,InvalidQty,InvalidControl];
        (SqlFinancialGraphOriginal Graph,SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,int Clients) Read(bool fresh=false)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==fixture.Epoch&&!checkpoint.Cursor.IsPartial&&
                graph.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                graph.Identity.ProtocolEpoch==fixture.Epoch&&!graph.Graph.HasOtherContract&&graph.Graph.Cells.Count==16599,"exact native Twin owner missing");
            using var count=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",conn,tx);
            using var r=count.ExecuteReader();Need(r.Read(),"native journal absent");
            long journal=r.GetInt64(0),applied=r.GetInt64(1);int unique=r.GetInt32(2),clients=r.GetInt32(3);r.Close();
            if(fresh&&fixture.Tab!="Estimate")
            {
                using var exact=new SqlCommand(RuntimeTwinTwoWpfClientsChecks.FreshSql,conn,tx);
                Need(Convert.ToInt32(exact.ExecuteScalar(),CultureInfo.InvariantCulture)==1,"exact independent cost-tab qty/sale roots missing");
            }
            using var check=new SqlCommand("""
                SELECT p.id,pr.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.procurement pr ON pr.position_id=p.id
                WHERE sy.contract_id=@doc AND p.id IN(@a,@b,@qty,@control) AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                AND pr.cost_price IS NULL AND pr.supplier_id>0 AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)
                ORDER BY p.id;
                """,conn,tx);
            check.Parameters.AddWithValue("@doc",document);check.Parameters.AddWithValue("@a",InvalidA);check.Parameters.AddWithValue("@b",b);check.Parameters.AddWithValue("@qty",fixture.Tab=="Estimate"?InvalidA:InvalidQty);check.Parameters.AddWithValue("@control",InvalidControl);
            var found=new Dictionary<long,long>();using(var cr=check.ExecuteReader())while(cr.Read())found.Add(SqlInteger.ReadInt64(cr,0),SqlInteger.ReadInt64(cr,1));
            Need(found.Count==ids.Length&&found[InvalidA]==4231&&found[InvalidControl]==4618,"exact retained procurement and actual NULL facts missing");
            tx.Commit();return(graph,checkpoint.Cursor,journal,applied,unique,clients);
        }
        var opening=Read(fresh:true);var graph=opening.Graph.Graph;var raw=ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
        var procurement=ClickCommitProcurement(cs,nonce,document,ids);
        Need(opening.Journal==0&&opening.Applied==0&&opening.Unique==0&&opening.Clients==0&&identity!.Rows.Count==1248&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
            ids.All(id=>identity.Rows[id] is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&!identity.HasChildren(id)&&Equals(raw[(id,"formulas")],"{}")&&raw[(id,"qty")] is double&&raw[(id,"price")] is double)&&
            SqlWriteValue.From(raw[(InvalidA,"price")]).MatchesNative(6690d)&&SqlWriteValue.From(raw[(b,"price")]).MatchesNative(fixture.Tab=="Estimate"?2380d:1716d)&&
            SqlWriteValue.From(raw[(InvalidControl,"price")]).MatchesNative(18180d)&&procurement.Length==ids.Length,"exact pristine ordinary root preimages missing");
        var target=new SqlWriteTarget(SqlWriteEntity.Position,b,"price");var mapTarget=new SqlWriteTarget(SqlWriteEntity.Position,b,"formulas");
        var logicalTarget=new SqlWriteTarget(SqlWriteEntity.Position,b,"formula_price");
        var old=SqlWriteValue.From(raw[(b,"price")]);var next=SqlWriteValue.From(8888d);var map=SqlWriteValue.From(raw[(b,"formulas")]);
        var ops=new HashSet<Guid>();

        void NativeImage(bool changed,long journal)
        {
            var now=Read();var actual=ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
            Need(now.Journal==journal&&now.Applied==journal&&now.Unique==journal&&now.Clients==(journal==0?0:1)&&
                now.Graph.Graph.OwnerId==graph.OwnerId&&now.Graph.Graph.Cells.Count==graph.Cells.Count&&
                graph.Cells.All(p=>now.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(changed&&p.Key==target?next:p.Value))&&
                raw.Count==actual.Count&&raw.All(p=>actual.TryGetValue(p.Key,out var observed)&&(changed&&p.Key==(b,"price")?next:SqlWriteValue.From(p.Value)).MatchesNative(observed))&&
                SameClickProcurement(procurement,ClickCommitProcurement(cs,nonce,document,ids))&&S("_scopedCursor") is SqlWriteFeedCursor current&&current.IsSameCompletedCheckpoint(now.Cursor),
                "native graph/receipt counter or procurement/control changed");
            Console.WriteLine($"TWIN_INVALID_NATIVE tab={fixture.Tab} journal={journal} invalid_original_exact=true graph_exact={graph.Cells.Count} procurement_exact=true cursor={now.Cursor.Version}");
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
        DataGrid grid;
        bool TabReady()=>Idle()&&Equals(S("_visibleEstimateMode"),fixture.Mode)&&S("_scopedCursor") is SqlWriteFeedCursor parent&&
            parent.IsSameCompletedCheckpoint(opening.Cursor)&&(fixture.Tab switch
            {
                "Materials"=>S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&material.IsCompletedContinuationOf(parent)&&
                    Equals(S("_materialsMode"),"kp")&&S("_materialsData") is CostMaterialsData,
                "Summary"=>S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&summary.IsCompletedContinuationOf(parent)&&
                    Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp")&&S("ScopedSummaryUnfiltered") is true&&S("_costSummaryData") is CostSummaryData,
                _=>true
            });
        if(fixture.Tab=="Estimate")grid=(DataGrid)page.FindName("EstimateGrid");
        else
        {
            Need(page.FindName(fixture.Tab+"ModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual target tab unavailable");
            ((RadioButton)page.FindName(fixture.Tab+"ModeTab")).IsChecked=true;
            Wait("actual target tab mounted",TabReady);
            grid=(DataGrid)((FrameworkElement)((Border)page.FindName(fixture.Tab+"Panel")).Child).FindName(fixture.Tab+"Grid");
        }
        Need(grid.IsLoaded&&grid.IsVisible&&grid.IsEnabled,"actual grid unavailable");
        DataGridColumn Column(string field)=>grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
            (RuntimeInputBurstChecks.NativeField(fixture.Tab,c.SortMemberPath)==field||RuntimeInputBurstChecks.NativeField(fixture.Tab,c.Header?.ToString()??"")==field));
        object Row(long id)=>grid.Items.Cast<object>().Single(r=>PhysicalId(r)==id);
        var moneyBefore=new Dictionary<long,string[]>();string[]? moneyAfter=null;
        string[] MaterialFrame(EstimateView.MaterialsRow row)=>MaterialPaint(row).Append(row.PendingAmountText).ToArray();
        string[] SummaryFrame(CostSummaryRow row)=>[SumText(row.MCost),SumText(row.MSell),
            SumText(row.MCost+row.WCost),SumText(row.MSell+row.WSell),SummaryMoneyDisplay.Margin(row.MCost,row.MSell).Text];
        if(fixture.Tab=="Materials")
        {
            var data=(CostMaterialsData)S("_materialsData")!;
            foreach(var id in ids)
            {
                var native=data.Positions.Single(p=>p.Id==id);
                Need(native is {ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:>0}&&Row(id) is EstimateView.MaterialsRow {Source:{}} view&&
                    view.Source==native&&native.Qty==Money.FromDouble((double)raw[(id,"qty")]!)&&native.Price==Money.FromDouble((double)raw[(id,"price")]!),"actual material root/quantity/sale basis differs");
                moneyBefore[id]=MaterialFrame(MaterialOracle(native));
                if(id==b)moneyAfter=MaterialFrame(MaterialOracle(native with{Price=8888m}));
            }
        }
        else if(fixture.Tab=="Summary")
        {
            var data=(CostSummaryData)S("_costSummaryData")!;
            foreach(var id in ids)
            {
                var native=data.Rows.Single(p=>p.Id==id);
                Need(native is {Kids:false,Work:false,Fact:false,FactPrice:null,NativeProcurementId:>0}&&
                    native.Qty==Money.FromDouble((double)raw[(id,"qty")]!)&&native.UPrice==Money.FromDouble((double)raw[(id,"price")]!),"actual summary root/quantity/sale basis differs");
                moneyBefore[id]=SummaryFrame(native);
                if(id!=b)continue;
                var post=SqlServerCostSummary.PreparedMoneyRows(data with{Rows=[native]},[id],[new SqlWriteChange(target,old,next)]).GetValueOrDefault(id);
                Need(post is not null,"canonical summary row money projection refused");
                moneyAfter=SummaryFrame(post!);
            }
        }
        bool Paint(bool changed)
        {
            foreach(var id in ids)
            {
                var row=Row(id);var qty=Money.FromDouble((double)raw[(id,"qty")]!);
                var value=changed&&id==b?next:SqlWriteValue.From(raw[(id,"price")]);
                if(value.Value is not double d||!MatchesText("price",Displayed(row,"price"),d.ToString("R",CultureInfo.InvariantCulture)))return false;
                if(row is EditableEstimateRow estimate)
                {
                    if(estimate.DisplayAmountText!=EstimateVisualPolicy.AmountText(Money.Amount(estimate.Source.Qty,Money.FromDouble(d))))return false;
                    continue;
                }
                if(!MatchesText("qty",Displayed(row,"qty"),qty.ToString(CultureInfo.InvariantCulture)))return false;
                if(id==InvalidA&&(raw[(id,"purchase_price")] is not double plan||
                    !MatchesText("purchase_price",Displayed(row,"purchase_price"),plan.ToString("R",CultureInfo.InvariantCulture))))return false;
                var expected=changed&&id==b?moneyAfter:moneyBefore[id];
                var actual=row switch {EstimateView.MaterialsRow material=>MaterialFrame(material),EstimateView.SummaryRow summary=>SummaryPaint(summary),_=>Array.Empty<string>()};
                if(expected is null||!actual.SequenceEqual(expected))
                {
                    Console.WriteLine($"TWIN_INVALID_MONEY tab={fixture.Tab} row={id} actual={string.Join("|",actual)} expected={string.Join("|",expected??[])}");
                    return false;
                }
            }
            return true;
        }
        TextBox? Editor()=>GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
        TextBox? Open(long id,string field,string input,string phase,out bool exactComposition)
        {
            exactComposition=false;var row=Row(id);var price=Column(field);var clock=Stopwatch.StartNew();
            grid.ScrollIntoView(row,price);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,price);
            Need(cell is not null,"actual editor cell not realized");
            GridEditingChecks.Click(cell!,1);
            if(!ReferenceEquals(grid.CurrentCell.Item,row)||!ReferenceEquals(grid.CurrentCell.Column,price)||!cell!.IsKeyboardFocusWithin||cell.IsEditing||Editor() is not null)
            {Console.WriteLine($"TWIN_INVALID_EDITOR tab={fixture.Tab} phase={phase} row={id} field={field} ready=false reason=selection_focus {State()}");return null;}
            DataGridBeginningEditEventArgs? begun=null;
            void Observe(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,price))begun=e;}
            grid.BeginningEdit+=Observe;
            TextCompositionEventArgs first;
            try{first=GridEditingChecks.TypeAtCell(cell,input[..1]);}finally{grid.BeginningEdit-=Observe;}
            var editor=Editor();
            bool ready=first.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input[..1]&&
                ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,price);
            Console.WriteLine($"TWIN_INVALID_EDITOR tab={fixture.Tab} phase={phase} row={id} field={field} ready={ready} beginning_seen={begun is not null} canceled={begun?.Cancel} next_ms={clock.Elapsed.TotalMilliseconds:F2} {State()}");
            if(!ready)return null;
            if(input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
            Need(ReferenceEquals(editor,Editor())&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,price),"actual composed editor owner lost");
            exactComposition=editor!.Text==input;
            Console.WriteLine($"TWIN_INVALID_COMPOSITION tab={fixture.Tab} phase={phase} row={id} field={field} requested={input} exact_raw={exactComposition}");
            return editor;
        }
        (int Commits,bool Canceled,double Ms) Enter(long id,string field)
        {
            var row=Row(id);var price=Column(field);int commits=0;bool canceled=false;
            void Observe(object? _,DataGridCellEditEndingEventArgs e)
            {
                if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,price)&&e.EditAction==DataGridEditAction.Commit){commits++;canceled|=e.Cancel;}
            }
            grid.CellEditEnding+=Observe;var clock=Stopwatch.StartNew();
            try{ScopedEnterHarness.Enter(grid);}finally{grid.CellEditEnding-=Observe;}
            return(commits,canceled,clock.Elapsed.TotalMilliseconds);
        }
        Need(Paint(false),"initial actual displayed root/control values differ");
        const string negative="-1";
        var cases=fixture.Tab=="Estimate"?new (long Id,string Field,string Input,string Phase)[]{(InvalidA,"price",invalid,"malformed_sale")}:
            new (long Id,string Field,string Input,string Phase)[]
            {
                (InvalidA,"purchase_price",invalid,"malformed_plan"),
                (InvalidQty,"qty",invalid,"malformed_qty"),
                (b,"price",invalid,"malformed_sale"),
                (InvalidQty,"qty",negative,"negative_qty"),
                (b,"price",negative,"negative_sale"),
                (InvalidA,"purchase_price",negative,"negative_plan")
            };
        Need(cases.All(c=>SqlServerDatabase.ValidateCellInput(c.Field,c.Input,out var numeric,out _,out _) is not null&&numeric)&&
            NumberText.Parse(negative)==-1m,"exact canonical refusal for ordinary price/quantity only");
        using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write))
            System.Text.Json.JsonSerializer.Serialize(marker,new{Fixture=fixture,InvalidDocument,ids,StartedUtc=DateTime.UtcNow});
        Window.GetWindow(page)!.Activate();
        int exactRefusals=0,escapedCount=0,preventedCount=0;
        foreach(var test in cases)
        {
            var malformed=Open(test.Id,test.Field,test.Input,test.Phase,out bool malformedExact);
            if(malformed is null){NativeImage(false,0);return 1;}
            var retainedInput=malformed.Text;
            // A filtered invalid input is not the requested Enter refusal.
            // Never submit its potentially valid remainder.
            var entered=malformedExact?Enter(test.Id,test.Field):(Commits:0,Canceled:false,Ms:double.NaN);
            bool immediateRetained=ReferenceEquals(malformed,Editor())&&malformed.Text==retainedInput;
            bool immediateRefusal=immediateRetained&&!Pending()&&History().Length==0&&(!malformedExact||entered.Commits==1&&entered.Canceled);
            Console.WriteLine($"TWIN_INVALID_ENTER tab={fixture.Tab} phase={test.Phase} row={test.Id} field={test.Field} raw={test.Input} attempted={malformedExact} commits={entered.Commits} canceled={entered.Canceled} retained={immediateRetained} refused_before_admission={immediateRefusal} enter_ms={entered.Ms:F2} {State()}");
            if(!Idle()||Pending())Program.PumpUntil(()=>Unsafe()||Idle()&&!Pending(),"natural invalid outcome, without retry");
            if(S("_scopedUnresolved") is not null||Pending())
            {Console.WriteLine($"TWIN_INVALID_STOP tab={fixture.Tab} phase={test.Phase} reason=unsettled_unknown no_replay=true {State()}");return 1;}
            NativeImage(false,0);
            bool retained=ReferenceEquals(malformed,Editor())&&malformed.Text==retainedInput;
            bool refusal=immediateRefusal&&History().Length==0&&History(false).Length==0&&retained;
            Console.WriteLine($"TWIN_INVALID_REFUSAL tab={fixture.Tab} phase={test.Phase} native_j0=true retained={retained} validation_refused={malformedExact&&refusal} input_prevented={!malformedExact} {State()}");
            if(Unsafe()||page.HasCellRecovery||!retained||!refusal)
            {
                // A closed editor or preserved recovery draft is a diagnostic
                // failure for this scenario. Never clear or replay it.
                Console.WriteLine($"TWIN_INVALID_STOP tab={fixture.Tab} phase={test.Phase} reason=malformed_draft_not_safely_escapable native_j0=true no_replay=true {State()}");
                return 1;
            }
            if(malformedExact)exactRefusals++;else preventedCount++;
            var source=PresentationSource.FromVisual(malformed)??throw new InvalidOperationException("invalid editor no longer mounted");
            int cancels=0;var escapeRow=Row(test.Id);var column=Column(test.Field);
            void ObserveEscape(object? _,DataGridCellEditEndingEventArgs e)
            {if(ReferenceEquals(e.Row.Item,escapeRow)&&ReferenceEquals(e.Column,column)&&e.EditAction==DataGridEditAction.Cancel)cancels++;}
            grid.CellEditEnding+=ObserveEscape;
            try
            {
                var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                malformed.RaiseEvent(key);if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;malformed.RaiseEvent(key);}
            }
            finally{grid.CellEditEnding-=ObserveEscape;}
            bool escaped=Editor() is null&&!page.HasCellRecovery&&!Unsafe()&&!Pending()&&History().Length==0&&Paint(false);
            Console.WriteLine($"TWIN_INVALID_ESCAPE tab={fixture.Tab} phase={test.Phase} escaped={escaped} cancel_events={cancels} row_pending={GridEditInteraction.HasPendingEdit(grid)} {State()}");
            if(!escaped){NativeImage(false,0);return 1;}
            escapedCount++;
            // The very next distinct editor is offered immediately. Native
            // J0 was verified BEFORE Escape, no SQL or forced finish here.
        }
        // No SQL reader, extra dispatcher pump, forced row finish or retry
        // between the actual Escape and the next distinct user-like editor.
        var legitimate=Open(b,"price",valid,"next_after_escape",out bool legitimateExact);
        if(legitimate is null||!legitimateExact){NativeImage(false,0);return 1;}
        var nextEnter=Enter(b,"price");bool nextClosed=Editor() is null;bool nextImmediate=nextClosed&&Paint(true);
        Console.WriteLine($"TWIN_INVALID_NEXT tab={fixture.Tab} commits={nextEnter.Commits} canceled={nextEnter.Canceled} closed={nextClosed} immediate={nextImmediate} enter_ms={nextEnter.Ms:F2} {State()}");
        if(!Idle()||Pending())Program.PumpUntil(()=>Unsafe()||Idle()&&!Pending(),"ordinary legitimate outcome");
        if(Unsafe()||page.HasCellRecovery||Pending())return 1;
        var confirmed=History();Need(confirmed.Length<=1&&History(false).Length==0,"unexpected own history");
        if(confirmed.Length==0){NativeImage(false,0);return 1;}
        Receipt(confirmed[0],true);NativeImage(true,1);bool terminal=Paint(true);
        if(Editor() is not null)return 1; // do not discard an unexpected draft to make Undo pass
        CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
        Wait("actual own legitimate Undo",()=>Idle()&&History().Length==0&&History(false).Length==1);
        Receipt(History(false)[^1],false);NativeImage(false,2);bool restored=Paint(false);
        bool pass=exactRefusals==cases.Length&&escapedCount==cases.Length&&nextEnter.Commits==1&&!nextEnter.Canceled&&nextImmediate&&terminal&&restored&&ops.Count==2;
        Console.WriteLine($"TWIN_INVALID_TERMINAL tab={fixture.Tab} rejected_j0={exactRefusals==cases.Length} exact_refusals={exactRefusals}/{cases.Length} input_prevented={preventedCount} actual_escape={escapedCount==cases.Length} next_admitted=true immediate={nextImmediate} terminal_visible={terminal} native_restore=true ui_restore={restored} exact_own_receipts={ops.Count} pass={pass} no_replay=true");
        return pass?0:1;
    }
}
