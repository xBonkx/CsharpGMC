using System.Data;
using System.Diagnostics;
using System.Globalization;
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

// The exact ordinary-looking Summary unit refused at index 8 of natural
// seed 28122026. Contrast real idle typed admission and the same new editor
// after an independent native price Enter. No artificial lock or retry.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaTvinsUnitFlag="GMC_INPUT_FINALQA_TVINS_UNIT";
    private const string TvinsUnitDb="GmcSmetaPilot_Test_Dot_FinalQA_ContextTvinsUnit_20261227B";
    private static readonly Guid TvinsUnitGuid=new("7a279640-3fcf-46ca-8ff9-0a7d588a672a");
    private static readonly Guid TvinsUnitEpoch=new("55535802-d49f-4bda-bec6-586973792310");
    private const string TvinsUnitDeployment="1b37f12d2af6446591652f1b3ecbb1d0";
    private const string TvinsUnitEvidence=@"C:\Users\user\GMC_S01_Dot_20261225\finalqa-tvins-unit-B";
    private const long UnitPrior=57339,UnitTarget=68663;

    private sealed record UnitNative(SqlFinancialGraphOriginal Graph,SqlEstimateIdentityOriginal Identity,
        SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,int Clients,string? CatalogKey);

    private static int RunFinalQaTvinsUnit(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY",
            "GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaTvinsUnitFlag};
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TVINS_UNIT "+why);}
        Need(Env(FinalQaTvinsUnitFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==20066&&Env("GMC_COST_DOCUMENT")=="20066"&&Env("GMC_COST_DEPLOYMENT")==TvinsUnitDeployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==TvinsUnitGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==TvinsUnitEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==TvinsUnitDb&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,
            "exact_one_fresh_unit_fixture");
        object? State(string key)=>Member(page,key);
        object? Call(string name,params object?[] args)=>typeof(EstimateView).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(page,args);
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true||
            State("_scopedQueue") is ContractCellSaveQueue q&&q.Blocked||page.HasCellRecovery;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Pending()=>page.HasUnsettledCacheWrites||State("_scopedWritePending") is true||State("_inputReadback") is not null;
        void Wait(Func<bool> done,string name)
        {Program.PumpUntil(()=>Unsafe()||done(),name);Need(!Unsafe()&&done(),name);}
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State(stack)!).ToArray();
        var session=State("_scopedSession") is Guid sid?sid:Guid.Empty;
        const long a=UnitPrior,b=UnitTarget;
        long[] ids=[a,b];const string oldUnit="\u0448\u0442",newUnit="\u043c",targetName="\u0420\u0430\u0441\u0445\u043e\u0434\u043d\u044b\u0435 \u043c\u0430\u0442\u0435\u0440\u0438\u0430\u043b\u044b";

        UnitNative Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==TvinsUnitEpoch&&!checkpoint.Cursor.IsPartial&&
                graph.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,AgreementId:null,BaseContractId:null}&&
                graph.Identity.ProtocolEpoch==TvinsUnitEpoch&&!graph.Graph.HasOtherContract,"exact_native_owner");
            var identity=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,default,estimateCells:true);
            long journal,applied;int unique,clients;
            using(var cmd=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",conn,tx))
            using(var r=cmd.ExecuteReader())
            {Need(r.Read(),"native_journal");journal=r.GetInt64(0);applied=r.GetInt64(1);unique=r.GetInt32(2);clients=r.GetInt32(3);}
            string? key=null;
            if(identity.Rows[b].Catalog.Value is long cat)
            {
                using var cmd=new SqlCommand("SELECT [key] FROM dbo.catalog_items WHERE id=@cat",conn,tx);
                cmd.Parameters.AddWithValue("@cat",cat);key=cmd.ExecuteScalar() as string;
            }
            tx.Commit();return new(graph,identity,checkpoint.Cursor,journal,applied,unique,clients,key);
        }

        Wait(Idle,"original_settled");
        Need(page.FindName("SummaryModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual_summary_tab");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Wait(()=>Idle()&&Equals(State("_visibleEstimateMode"),"summary")&&State("_costSummaryData") is CostSummaryData,"actual_summary_owner");
        page.UpdateLayout();
        var grid=(DataGrid)((FrameworkElement)((Border)page.FindName("SummaryPanel")).Child).FindName("SummaryGrid");
        DataGridColumn Col(string field)=>grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
            (RuntimeInputBurstChecks.NativeField("Summary",string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath)
             ??RuntimeInputBurstChecks.NativeField("Summary",c.Header?.ToString()??""))==field);
        EstimateView.SummaryRow Row(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.PositionId==id&&r.Kind=="pos"&&
            !r.IsTransport&&!r.IsWork&&r.MemberIds is [var member]&&member==id);
        var unitCol=Col("unit");var priceCol=Col("price");
        var opening=Read();
        var ia=opening.Identity.Rows[a];var ib=opening.Identity.Rows[b];
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        bool NativeNumber(long id,string field,double amount)=>opening.Graph.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var value)&&value.MatchesNative(amount);
        Need(session!=Guid.Empty&&opening is {Journal:0,Applied:0,Unique:0}&&floor is not null&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
            opening.Identity.Rows.Count==1248&&History().Length==0&&
            ia is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&ib is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&
            !opening.Identity.HasChildren(a)&&!opening.Identity.HasChildren(b)&&!SqlEstimateIdentityOriginal.Summary(ib)&&
            ia.System==32564&&ia.Quantity.MatchesNative(2d)&&ia.Catalog.MatchesNative(226L)&&ia.Unit.MatchesNative(oldUnit)&&
            NativeNumber(a,"price",152d)&&NativeNumber(a,"purchase_price",52d)&&
            ib.System==32647&&ib.Name.MatchesNative(targetName)&&ib.Unit.MatchesNative(oldUnit)&&
            ib.Quantity.MatchesNative(1d)&&NativeNumber(b,"price",0d)&&NativeNumber(b,"purchase_price",1000000d)&&ib.Catalog.MatchesNative(161L)&&
            opening.CatalogKey==Catalog.Key(targetName,oldUnit)&&!EstimateStatistics.IsWorkName(targetName)&&Area.AutoArea(targetName,newUnit).Value is null,
            "exact_native_two_root_shape");
        Need(Call("SummaryFinancialRoot",Row(a),"m_uprice",(EstimateDocument)State("_estimate")!) is not null,
            "actual_existing_independent_price_offer");
        var raw=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
        var proc=ClickCommitProcurement(connection,nonce,document,ids);
        Need(proc.Length==1,"one_prior_procurement_and_target_absence");
        var oldSale=Convert.ToDouble(raw[(a,"price")],CultureInfo.InvariantCulture);
        var newSale=oldSale+1.25;

        // Observe the actual existing guards, outside the measured first key.
        // Never set a guard, use a returned proof to force admission, or dispatch a command.
        void Probe(string phase,EstimateView.SummaryRow row)
        {
            var basis=State("_scopedSummaryFinancial");
            var label=Call("SummaryCostTabIdentity",row,"unit") as SqlEstimateIdentityOriginal;
            var summaryOffer=Call("SummaryFinancialRoot",row,"unit",(EstimateDocument)State("_estimate")!);
            var burst=State("_scopedCellBurst");
            var roots=basis is null?null:Member(basis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
            var plans=State("_scopedSummaryPlans");
            bool plan=plans is IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> entries&&entries.ContainsKey(b);
            var parentBasis=State("_scopedEstimateFinancial");
            var tabOriginal=basis is null?null:Member(basis,"Original") as SqlFinancialGraphOriginal;
            var parentOriginal=parentBasis is null?null:Member(parentBasis,"Original") as SqlFinancialGraphOriginal;
            var parentRoots=parentBasis is null?null:Member(parentBasis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
            var tabOperand=roots?.Operands.GetValueOrDefault(b);
            var parentOperand=parentRoots?.Operands.GetValueOrDefault(b);
            bool sameOperands=tabOperand is not null&&parentOperand is not null&&
                SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,tabOperand);
            bool parentCurrent=basis is not null&&Call("SameFinancialRootNativeParent",basis,b,false,true) is true;
            bool exactIdentity=basis is not null&&label is not null&&Call("FinancialRootIdentityAvailable",b,"summary",basis,label,"unit") is true;
            Console.WriteLine($"TVINS_UNIT_PROBE phase={phase} current={State("_visibleEstimateMode")} idle={Idle()} pending={Pending()} "+
                $"label={label is not null} root_offer={summaryOffer is not null} financial_identity={exactIdentity} root_operand={roots?.Operands.ContainsKey(b)==true} plan={plan} "+
                $"summary_allowed={Call("SummaryCellAllowed",row,"unit")} burst_scalar={Call("SummaryBurstScalarReady",row,"unit",false)} "+
                $"parent_absence={parentOriginal?.IndependentCompanyQuantities?.Contains(b)==true} tab_absence={tabOriginal?.IndependentCompanyQuantities?.Contains(b)==true} "+
                $"parent_operand={parentOperand is not null} parent_native_same={sameOperands} parent_current={parentCurrent} "+
                $"parent_null_fact={parentOperand?.Fact.Value is null} tab_null_fact={tabOperand?.Fact.Value is null} "+
                $"display_owner={State("SummaryDisplayOwnerCurrent")} refreshing={State("_refreshing")} write_pending={State("_scopedWritePending")} "+
                $"burst_financial={burst is not null&&Member(burst,"FinancialRootBasis") is not null} native_row={row.MemberIds.Length==1&&row.PositionId==b} "+
                $"work={row.IsWork} fact={row.IsFact} kids={row.HasKids} transport={row.IsTransport} summary_mode={State("_summaryMode")} sort={State("_summarySort")}");
        }

        // Claim once before the earliest actual input; no replay even if
        // actual idle admission refuses. Both native writes require this pin.
        Directory.CreateDirectory(TvinsUnitEvidence);
        using(var consumed=new FileStream(Path.Combine(TvinsUnitEvidence,TvinsUnitGuid.ToString("N")+".consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {using var writer=new StreamWriter(consumed,leaveOpen:true);writer.WriteLine($"session={session:D}");writer.Flush();consumed.Flush(true);}
        TextBox? FirstUnit(string input,out bool pendingAtKey,out double ms)
        {
            var row=Row(b);grid.ScrollIntoView(row,unitCol);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,unitCol)??throw new InvalidOperationException("unit target not mounted");
            GridEditingChecks.Click(cell,1);
            Need(ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,unitCol)&&cell.IsKeyboardFocusWithin&&
                !cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null,"actual clean unit click");
            pendingAtKey=Pending();var timer=Stopwatch.StartNew();
            bool? canceled=null;
            void Observe(object? _,DataGridBeginningEditEventArgs e)
            {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,unitCol))canceled=e.Cancel;}
            grid.BeginningEdit+=Observe;
            TextCompositionEventArgs first;
            try{first=GridEditingChecks.TypeAtCell(cell,input[..1]);}
            finally{grid.BeginningEdit-=Observe;}
            ms=timer.Elapsed.TotalMilliseconds;
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            bool ready=first.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input[..1]&&
                ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,unitCol);
            Console.WriteLine($"TVINS_UNIT_FIRST ready={ready} beginning_cancel={canceled} pending_before_key={pendingAtKey} first_ms={ms:F2}");
            if(!ready){Need(editor is null&&!cell.IsEditing,"unexpected_editor_not_canceled");return null;}
            if(input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
            Need(editor!.Text==input&&ReferenceEquals(grid.CurrentCell.Item,row),"exact_unit_text");
            return editor;
        }
        void Escape(TextBox editor)
        {
            var source=PresentationSource.FromVisual(editor)??throw new InvalidOperationException("unit editor not mounted");
            var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
            editor.RaiseEvent(key);if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(key);}
            Need(GridEditInteraction.EditingCellContent(grid) is null&&GridEditInteraction.FinishIdleRowEdit(grid),"actual Escape unit draft");
        }
        Probe("idle_before",Row(b));
        var idleEditor=FirstUnit(oldUnit,out bool idlePending,out _);
        if(idleEditor is not null)Escape(idleEditor);
        Wait(Idle,"idle_unit_probe_settled");
        var idleRead=Read();
        Need(!idlePending&&idleRead.Journal==0&&History().Length==0&&SqlLinkedFinancialGraph.Same(opening.Graph.Graph,idleRead.Graph.Graph)&&
            opening.Identity.Rows.All(p=>idleRead.Identity.Rows.TryGetValue(p.Key,out var val)&&val==p.Value),
            "idle_actual_probe_no_native_mutation");
        Probe("idle_after",Row(b));
        Console.WriteLine($"TVINS_UNIT_IDLE ready={idleEditor is not null} native_unchanged=true");
        if(idleEditor is null)return 1;

        var nativeLabel=Call("SummaryCostTabIdentity",Row(b),"unit") as SqlEstimateIdentityOriginal;
        Need(nativeLabel is not null&&nativeLabel.Owner==opening.Identity.Owner&&
            SqlEstimateIdentityCommand.SupportsCostTabRootText(nativeLabel,b,"unit"),"exact_existing_native_unit_writer");
        var preparatory=SqlEstimateIdentityCommand.CreateCostTabRootText(nativeLabel! ,b,"unit",newUnit,Guid.NewGuid(),session);
        Need(preparatory.Intent.Changes is [var unitChange]&&unitChange.Target==new SqlWriteTarget(SqlWriteEntity.Position,b,"unit")&&
            unitChange.Expected.MatchesNative(oldUnit)&&unitChange.Desired.MatchesNative(newUnit),"native_identity_prepare_only");
        _=SqlWriteExecutor.Prepare(preparatory.Intent,preparatory);

        var first=new Sample(new Slot(1,"price",a,true)){Input=newSale.ToString("0.00",CultureInfo.InvariantCulture),NativeBefore=raw[(a,"price")]};
        Need(Gesture(grid,Row(a),priceCol,first,enterStarting:()=>{}),"actual_independent_prior_price");
        var prefix=State("_scopedCellBurst");
        Console.WriteLine($"TVINS_UNIT_PRIOR enter={first.EnterMs:F2} pending={Pending()} burst={prefix is not null}");
        var bEditor=FirstUnit(newUnit,out bool held,out _);
        bool committed=false;
        if(bEditor is not null)
        {
            if(held&&prefix is not null&&!Unsafe())
            {
                ScopedEnterHarness.Enter(grid);
                committed=GridEditInteraction.EditingCellContent(grid) is null&&Displayed(Row(b),"unit")==newUnit;
                Need(committed,"actual_unit_Enter_failed_no_replay");
            }
            else Escape(bEditor);
        }
        Probe("after_adjacent_unit",Row(b));
        Console.WriteLine($"TVINS_UNIT_ADJACENT held={held} ready={bEditor is not null} committed={committed}");
        Wait(Idle,"native_forward_terminal");
        var history=History();
        var expectedCount=committed?2:1;
        Need(history.Length==expectedCount,"exact_known_forward_history");
        var forward=Read();
        SqlWriteValue Price(double x)=>SqlWriteValue.From(x);
        bool GraphExact(UnitNative actual,double sale,string unit)=>actual.Graph.Graph.OwnerId==opening.Graph.Graph.OwnerId&&
            actual.Graph.Graph.Cells.Count==opening.Graph.Graph.Cells.Count&&opening.Graph.Graph.Cells.All(p=>
                actual.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Key==new SqlWriteTarget(SqlWriteEntity.Position,a,"price")?
                    Price(sale):p.Key==new SqlWriteTarget(SqlWriteEntity.Position,b,"unit")?SqlWriteValue.From(unit):p.Value));
        bool IdentityExact(UnitNative actual,string unit,long catalog)=>actual.Identity.Rows.Count==opening.Identity.Rows.Count&&
            opening.Identity.Rows.All(p=>actual.Identity.Rows.TryGetValue(p.Key,out var row)&&row==
                (p.Key==b?p.Value with {Unit=SqlWriteValue.From(unit),Catalog=SqlWriteValue.From(catalog)}:p.Value));
        bool JournalExact(UnitNative actual,int count)=>actual.Journal==count&&actual.Applied==count&&actual.Unique==count&&actual.Clients==1;
        void VerifyStep((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,long id,string field,object before,object after)
        {
            Need(!step.Result.AlreadyRecorded&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&
                step.Result.Receipt!.Changes.Count(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field)&&
                    c.Before.MatchesNative(before)&&c.After.MatchesNative(after))==1,"exact_native_step");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,step.Command.Intent,step.Result);
            if(step.Result.Receipt.GeneratedIdentity is {} artifact)
                Need(SqlWriteGeneratedIds.ReadPayload(conn,tx,step.Command.Intent,artifact.Length,default) is {} actual&&actual.AsSpan().SequenceEqual(artifact),"native_generated_artifact");
            tx.Commit();
        }
        VerifyStep(history[0],a,"price",oldSale,newSale);
        long catalog=161;
        if(committed)
        {
            VerifyStep(history[1],b,"unit",oldUnit,newUnit);
            Need(history[1].Command.Adapter is SqlEstimateIdentityCommand&&history[1].Result.Receipt!.GeneratedIdentity is not null,"actual_common_identity_adapter");
            var command=(SqlEstimateIdentityCommand)history[1].Command.Adapter;
            var delta=command.DecodeProof(history[1].Result.Receipt!.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(history[1].Command.Intent));
            Need(delta.Keys.SequenceEqual([b])&&delta[b].Before==161&&delta[b].After is >0,"exact_native_catalog_assignment");
            catalog=delta[b].After!.Value;
        }
        Need(JournalExact(forward,expectedCount)&&GraphExact(forward,newSale,committed?newUnit:oldUnit)&&
            IdentityExact(forward,committed?newUnit:oldUnit,catalog)&&forward.CatalogKey==Catalog.Key(targetName,committed?newUnit:oldUnit)&&
            SameClickProcurement(proc,ClickCommitProcurement(connection,nonce,document,ids)),"all_exact_forward_native");
        Console.WriteLine($"TVINS_UNIT_FORWARD journal={forward.Journal} exact=true unit_committed={committed}");
        // Only fully proved positive own steps are reversed, once each.
        for(int i=expectedCount-1;i>=0;i--)
        {
            Need(page.FindName("UndoButton") is Button {IsEnabled:true},"actual_own_undo_enabled");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(()=>Idle()&&History().Length==i&&History("_scopedRedo").Length==expectedCount-i,"actual_own_inverse");
            var inverse=History("_scopedRedo")[^1];
            if(i==1)
            {
                VerifyStep(inverse,b,"unit",newUnit,oldUnit);
                Need(inverse.Command.Adapter is SqlEstimateIdentityCommand&&inverse.Result.Receipt!.GeneratedIdentity is not null,"own_unit_inverse_artifact");
                var reverse=((SqlEstimateIdentityCommand)inverse.Command.Adapter).DecodeProof(inverse.Result.Receipt!.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(inverse.Command.Intent));
                Need(reverse.Keys.SequenceEqual([b])&&reverse[b].Before==catalog&&reverse[b].After==161,"exact_reverse_catalog_assignment");
            }
            else VerifyStep(inverse,a,"price",newSale,oldSale);
            var stepNative=Read();
            Need(JournalExact(stepNative,2*expectedCount-i)&&GraphExact(stepNative,i==1?newSale:oldSale,oldUnit)&&
                IdentityExact(stepNative,oldUnit,161)&&stepNative.CatalogKey==Catalog.Key(targetName,oldUnit),"exact_native_inverse_state");
        }
        var restored=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
        bool same=raw.Count==restored.Count&&raw.All(p=>restored.TryGetValue(p.Key,out var val)&&SqlWriteValue.From(p.Value).MatchesNative(val))&&
            SameClickProcurement(proc,ClickCommitProcurement(connection,nonce,document,ids));
        Console.WriteLine($"TVINS_UNIT_TERMINAL idle_ready=true held={held} adjacent_ready={bEditor is not null} unit_committed={committed} "+
            $"journal={2*expectedCount} own_inverses={expectedCount} raw_restored={same} no_replay=true");
        return held&&committed&&same?0:1;
    }
}
