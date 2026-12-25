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

// The actual runtime startup lease and disposable DB GUID have already been
// checked. No synthetic row/receipt, direct writer/admission call or input retry.
internal static class RuntimeWarmPlanPairChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static readonly long[] SeededRoots=[71124,71125,71126,71128,71129,71130];
    private static readonly CultureInfo Ru=CultureInfo.GetCultureInfo("ru-RU");
    private sealed record Edit(long Id,string Field,double Before,double After,string Tab);

    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("WARM_PLAN_PAIR: "+why);
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        var coldPairModes=new[]{"GMC_INPUT_COLD_SUMMARY_NOTE_PAIR","GMC_INPUT_COLD_SUMMARY_UNIT_PAIR","GMC_INPUT_COLD_SUMMARY_UNIT_PLAN_PAIR"}
            .Count(flag=>Environment.GetEnvironmentVariable(flag)=="1");
        if(coldPairModes>0)
        {
            Need(coldPairModes==1 &&
                Environment.GetEnvironmentVariable("GMC_INPUT_WARM_IDENTITY_DIAGNOSTIC")!="1" &&
                Environment.GetEnvironmentVariable("GMC_INPUT_WARM_PLAN_PAIR_DIAGNOSTIC")!="1" &&
                Environment.GetEnvironmentVariable("GMC_INPUT_WARM_PLAN_PAIR_F")!="1","select exactly one reviewed test fixture");
            return RunColdSummaryNotePair(page,connection,nonce,document);
        }
        if(Environment.GetEnvironmentVariable("GMC_INPUT_WARM_IDENTITY_DIAGNOSTIC")=="1")
        {
            Need(Environment.GetEnvironmentVariable("GMC_INPUT_WARM_PLAN_PAIR_DIAGNOSTIC")!="1" &&
                Environment.GetEnvironmentVariable("GMC_INPUT_WARM_PLAN_PAIR_F")!="1","select exactly one reviewed test fixture");
            return RunIdentityDiagnostic(page,connection,nonce,document);
        }
        bool diagnostic=Environment.GetEnvironmentVariable("GMC_INPUT_WARM_PLAN_PAIR_DIAGNOSTIC")=="1";
        bool repeat=Environment.GetEnvironmentVariable("GMC_INPUT_WARM_PLAN_PAIR_F") == "1";
        if(diagnostic&&repeat)throw new InvalidOperationException("Select exact one reviewed pos-pair fixture");
        // Separate fresh restore: never replay the already confirmed A on the
        // original PosPair fixture.
        string expectedDb=repeat?"GmcSmetaPilot_Test_Dot_PosPairF_20261225":diagnostic?"GmcSmetaPilot_Test_Dot_PosPairB_20261225":"GmcSmetaPilot_Test_Dot_PosPairC_20261225";
        Guid expectedGuid=Guid.Parse(repeat?"7f59fd94-36ea-42c5-83c4-4699b95a7c4a":diagnostic?"efc99e8b-2e67-4af6-b2f1-15a6a6fba52c":"40853932-5ef9-4a10-a0d2-5d352e31430f");
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" || document!=30072 ||
            new SqlConnectionStringBuilder(connection).InitialCatalog!=expectedDb ||
            !Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var actualGuid) || actualGuid!=expectedGuid || repeat && (Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!="63f19dca3faa47108e27b513b9349f3e" || Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!="f54dcb77-26bb-4146-bb05-157ca4f0bdf7"))
            throw new InvalidOperationException("Reviewed fresh disposable pos-mode pair fixture required.");
        if(diagnostic&&!StartupTrace.Enabled)
            throw new InvalidOperationException("Diagnostic requires GMC_SMETA_STARTUP_TRACE_DIR.");
        object? State(string name)=>Member(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true;
        var session=(Guid)(State("_scopedSession")??throw new InvalidOperationException("Missing actual session"));
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
        void Show(string tab)
        {
            ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
            var mode=tab.ToLowerInvariant();
            Program.PumpUntil(()=>Unsafe() || Idle()&&Equals(State("_visibleEstimateMode"),mode),"warm "+tab);
            Need(!Unsafe() && Idle(),"unsafe state warming "+tab);
            page.UpdateLayout();
        }
        var kp=(DataGrid)page.FindName("EstimateGrid");
        var workColumn=kp.Columns.Single(c=>c.SortMemberPath=="work");
        var kpPlanColumn=kp.Columns.Single(c=>c.SortMemberPath=="purchase");
        // Expose the standard existing columns, as in the ordinary grid checks.
        // No plan/work command or admission state is altered.
        workColumn.Visibility=Visibility.Visible;kpPlanColumn.Visibility=Visibility.Visible;
        Show("Materials");
        var panel=(EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child;
        var materials=panel.MaterialsGrid;
        var planColumn=materials.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")== "purchase_price");
        Need(planColumn.Visibility==Visibility.Visible && !planColumn.IsReadOnly,"Materials plan column unavailable");
        EditableEstimateRow Kp(long id)=>kp.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem);
        EstimateView.MaterialsRow Mat(long id)=>materials.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==id&&!r.IsSystemHeader);
        TextBlock Footer= (TextBlock)page.FindName("TotalText");

        foreach(bool reverse in new[]{false,true})
        {
            Show("Estimate");workColumn.Visibility=Visibility.Visible;kpPlanColumn.Visibility=Visibility.Visible;
            Need(State("_estimate") is EstimateDocument {ContractId:30072,SmrMode:"pos",Locked:false} &&
                State("_scopedCells") is not null,"exact native pos-mode KP");
            var parent=(EstimateDocument)State("_estimate")!;
            Show("Materials");
            var source=(CostMaterialsData)(State("_materialsData")??throw new InvalidOperationException("Missing native Materials data"));
            Need(State("_scopedMaterialsCells") is not null && Equals(State("_materialsMode"),"kp") &&
                State("_scopedCursor") is SqlWriteFeedCursor floor && State("_scopedMaterialsCursor") is SqlWriteFeedCursor matCursor &&
                floor.IsSameCompletedCheckpoint(matCursor),"different warm owners/checkpoints");
            var native=ReadRows();
            Need(SeededRoots.All(id=>native.TryGetValue((id,"purchase_price"),out var plan)&&plan.MatchesNative(3d)&&
                native.TryGetValue((id,"work_price"),out var work)&&work.MatchesNative(2d)&&
                native.TryGetValue((id,"procurement_count"),out var count)&&count.MatchesNative(0L)),
                "fixture not the exact untouched seed; no replay");
            var candidates=SeededRoots.Where(id=>kp.Items.OfType<EditableEstimateRow>().Any(r=>r.Id==id&&!r.IsSystem) &&
                materials.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.PositionId==id&&!r.IsSystemHeader) &&
                native.TryGetValue((id,"purchase_price"),out var plan)&&plan.MatchesNative(3d)&&
                native.TryGetValue((id,"work_price"),out var work)&&work.MatchesNative(2d)).Where(id=>
            {
                var a=Kp(id);var b=Mat(id);
                return !a.IsSub&&!a.IsGroup&&!a.OutOfKp&&!a.IsAreaSummary&&a.Source.Qty>0m&&a.Source.WorkPrice==2m&&
                    b.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,Plan:3m} &&
                    !b.HasChildren&&!b.HasFact&&!b.IsSub&&!b.IsGroup&&a.Source.Qty==b.Source.Qty&&a.Source.Price==b.Source.Price;
            }).Take(2).ToArray();
            Need(candidates.Length==2,"two reviewed independent mounted native roots unavailable");
            long planId=candidates[reverse?1:0],workId=candidates[reverse?0:1];
            var planEdit=new Edit(planId,"purchase_price",3d,7d,"Materials");
            var workEdit=new Edit(workId,"work_price",2d,4d,"Estimate");
            var first=reverse?workEdit:planEdit;var second=reverse?planEdit:workEdit;
            var post=EstimateEditPreview.TryCreate(parent,[new(checked((int)workId),"work_price","4")])
                ??throw new InvalidOperationException("No canonical independent work total oracle");
            var planned=source.Positions.Select(p=>p.Id==planId?p with{Plan=7m}:p).ToArray();
            var tiles=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(planned),source.TransportAmount,source.TransportCost);
            var expectedPlanAmount=Money.Format(Money.Amount(Mat(planId).Source!.Qty,7m));
            bool ExactKp()=>kp.IsVisible && Kp(planId).PreviewPurchaseText==EstimateVisualPolicy.Money(7m) &&
                Kp(workId).PreviewWorkText==EstimateVisualPolicy.Money(4m) && Footer.Text==post.Totals.Total.ToString("N2",Ru);
            bool ExactMaterials(bool pending)=>materials.IsVisible &&
                Mat(planId).PendingCostText==Money.Format(7m) && Mat(planId).PendingPurchaseAmount==expectedPlanAmount &&
                Mat(workId).PendingAmountText==Money.Format(Money.Amount(Mat(workId).Source!.Qty,Mat(workId).Source!.Price)) &&
                panel.MatTileRevValue.Text==Money.Format(tiles.Rev) && panel.MatTileCostValue.Text==Money.Format(tiles.Cost) &&
                (!pending || panel.MatContractPreview.Visibility==Visibility.Visible &&
                    panel.MatContractPreview.Text.Contains(Money.Format(post.Totals.Total),StringComparison.Ordinal));

            Show(first.Tab);
            // Stabilize the exact owner row using an independent real SQL
            // transaction. The first UI writer cannot complete while this
            // native lock is held, and the next UI command is accepted anyway.
            int historyCount=History("_scopedUndo").Length;
            Need(historyCount==0,"this isolated run must own only its pair");
            object? burst=null,queue=null;
            var operations=new HashSet<Guid>();
            bool firstBorrow=false;
            bool Pending(int count)=>burst is not null&&ReferenceEquals(burst,State("_scopedCellBurst"))&&
                ReferenceEquals(queue,State("_scopedQueue"))&&queue is ContractCellSaveQueue {PendingCount:>0,Blocked:false} &&
                Member(burst,"Accepted") is System.Collections.IEnumerable entries &&
                entries.Cast<object>().Count()==count&&entries.Cast<object>().All(e=>Member(e,"Completion") is Task {IsCompleted:false})&&
                History("_scopedUndo").Length==historyCount&&!Unsafe();
            void Await(string operation,Func<bool> predicate)
            {
                var clock=Stopwatch.StartNew();
                Program.PumpUntil(()=>predicate()||Unsafe()||clock.Elapsed>TimeSpan.FromSeconds(4),operation);
                Need(!Unsafe()&&predicate(),operation+" refused/missing before ACK (no retry)");
            }
            void SwitchHeld(string tab)
            {
                var clock=Stopwatch.StartNew();
                ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
                Await("held tab "+tab,()=>Equals(State("_visibleEstimateMode"),tab.ToLowerInvariant())&&
                    (tab=="Estimate"?kp.IsVisible:materials.IsVisible));
                Console.WriteLine($"WARM_PLAN_PAIR_SWITCH direction={reverse} tab={tab} held=True ms={clock.Elapsed.TotalMilliseconds:F1}");
            }
            // Only observe existing state; no invocation of writer/admission,
            // no forcing a lazy row map, and no changing any owner or token.
            void Diagnose(string phase)
            {
                if(!diagnostic)return;
                var m=Mat(planId);var k=Kp(planId);var tab=State("_acceptedCellTab");
                var entries=(Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray()??[];
                var cmd=entries.Length==1?Member(entries[0],"Command") as SqlWritePreparedCommand:null;
                object? paint=null;
                if(State("_materialsSalePreviews") is System.Collections.IDictionary paints)
                    foreach(System.Collections.DictionaryEntry p in paints)
                        if(ReferenceEquals(Member(p.Key,"Item1"),m)&&Member(p.Key,"Item2")?.ToString()=="Cost")
                        {paint=p.Value;break;}
                var batch=Member(paint,"Batch");var token=Member(paint,"Token");
                var before=Member(batch,"Before") as IReadOnlyDictionary<long,CostMaterialsPosition>;
                var after=Member(batch,"After") as IReadOnlyDictionary<long,CostMaterialsPosition>;
                SqlScopedNumericCell? Number(string state,string field)=>
                    Member(State(state),"Numbers") is IReadOnlyDictionary<(long,string),SqlScopedNumericCell> numbers
                        ? numbers.GetValueOrDefault((planId,field)):null;
                bool SameNumber(string field)=>Number("_scopedCells",field) is {} a&&Number("_scopedMaterialsCells",field) is {} b&&
                    SqlPlainPositionRead.SameIdentity(a.Identity,b.Identity)&&a.FormulaEvidence.Value is null&&b.FormulaEvidence.Value is null&&a.Value.Equals(b.Value);
                var floor=State("_scopedCursor") as SqlWriteFeedCursor;
                bool SameFloor(string key)=>floor is not null&&State(key) is SqlWriteFeedCursor cursor&&floor.IsSameCompletedCheckpoint(cursor);
                var index=State("_rowViewIndex");
                var mounted=Member(index,"_byPositionId") as System.Collections.IDictionary;
                var key=checked((int)planId);
                bool present=mounted?.Contains(key)==true;
                var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
                var revision=State("_serverRevision");
                Console.WriteLine($"WARM_PLAN_DIAG phase={phase} mode={State("_visibleEstimateMode")} unsafe={Unsafe()} pending={Pending(1)} accepted={tab is not null} accepted_same_burst={ReferenceEquals(Member(tab,"Burst"),burst)} source_row={ReferenceEquals(Member(tab,"Row"),m)} source_grid_same={ReferenceEquals(Member(tab,"Rows"),materials.ItemsSource)} shared={Member(tab,"SharedPrice") is not null} first_preview={entries.Length==1&&Member(entries[0],"PricePreview") is not null} ordinary_command={cmd?.Adapter is SqlPurchasePriceKeyCommand} financial_basis={Member(burst,"FinancialRootBasis") is not null} addressed={Member(burst,"AddressedPurchaseLane") is true} running={Member(burst,"Running") is true} history={History("_scopedUndo").Length}");
                Console.WriteLine($"WARM_PLAN_DIAG_NATIVE phase={phase} plan_same={SameNumber("purchase_price")} qty_same={SameNumber("qty")} sale_same={SameNumber("price")} kp_plan_before={Number("_scopedCells","purchase_price")?.Value.MatchesNative(3d)==true} kp_mount={present&&ReferenceEquals(mounted![key],k)} identity={identity?.Rows.ContainsKey(planId)==true} identity_floor={ReferenceEquals(State("_scopedIdentityCursor"),floor)} materials_floor={SameFloor("_scopedMaterialsCursor")} materials_basis={ReferenceEquals(State("_scopedMaterialsCursor"),State("_materialsFeedBasis"))} materials_observed={SameFloor("_materialsFeedObserved")} estimate_observed={SameFloor("_scopedFeedCursor")} kp_revision={Equals(State("_publishedEstimateRevision"),revision)} materials_revision={Equals(State("_materialsRevision"),revision)}");
                Console.WriteLine($"WARM_PLAN_DIAG_TOKEN phase={phase} matched_paint={paint is not null} pending={Equals(Member(paint,"SettledAfter"),long.MaxValue)} financial={Member(paint,"Financial") is true} superseded={Member(paint,"SupersededFinancial") is true} uncertain={Member(paint,"Uncertain") is true} source_snapshot={ReferenceEquals(Member(paint,"Snapshot"),State("_materialsData"))} visit={Equals(Member(paint,"Visit"),State("_materialsFeedVisit"))} writer={cmd is not null&&ReferenceEquals(Member(batch,"NativeWriter"),cmd)} inputs={cmd is not null&&ReferenceEquals(Member(batch,"Inputs"),cmd.Intent.Changes)} before_row={before?.Count==1&&ReferenceEquals(before.GetValueOrDefault(planId),m.Source)} after_plan={after?.Count==1&&after.GetValueOrDefault(planId)?.Plan==7m} token_text={Equals(Member(token,"Text"),EstimateVisualPolicy.Money(7m))} source_visible_plan={m.PendingCostText==Money.Format(7m)} kp_borrow_exact={k.PreviewPurchaseText==EstimateVisualPolicy.Money(7m)} kp_original_display={k.PreviewPurchaseText==k.PurchaseText}");
            }

            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
            {
                try
                {
                    using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions c WHERE c.parent_id=p.id)",conn,tx);
                    hold.Parameters.AddWithValue("@id",first.Id);hold.Parameters.AddWithValue("@doc",document);hold.CommandTimeout=5;
                    Need(Convert.ToInt64(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==first.Id,"native lock not acquired");
                    Diagnose("before_A");
                    Gesture(first);burst=State("_scopedCellBurst");queue=State("_scopedQueue");
                    Await("first actual queue head",()=>Pending(1));
                    Diagnose("A_held_before_switch");
                    SwitchHeld(second.Tab);
                    Diagnose("immediate_after_switch");
                    if(diagnostic)
                    {
                        // Only the first actual A is tested in this diagnostic.
                        // Do not attempt B regardless of the observation.
                        var clock=Stopwatch.StartNew();
                        Program.PumpUntil(()=>Unsafe()||Kp(planId).PreviewPurchaseText==EstimateVisualPolicy.Money(7m)||
                            clock.Elapsed>TimeSpan.FromSeconds(4),"diagnostic first warm borrow");
                        firstBorrow=Pending(1)&&Kp(planId).PreviewPurchaseText==EstimateVisualPolicy.Money(7m);
                        Diagnose("settled_local_while_A_held");
                    }
                    else
                    {
                    Await("first visible across warmed views",()=>reverse?materials.IsVisible:
                        Kp(planId).PreviewPurchaseText==EstimateVisualPolicy.Money(7m));
                    Gesture(second);
                    Await("independent second command accepted",()=>Pending(2));
                    var accepted=((System.Collections.IEnumerable)Member(burst,"Accepted")!).Cast<object>().ToArray();
                    Need(accepted[0] is {} head && accepted[1] is {} tail &&
                        Member(head,"Command") is SqlWritePreparedCommand a && Member(tail,"Command") is SqlWritePreparedCommand b &&
                        a.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,first.Id,first.Field)) &&
                        b.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,second.Id,second.Field)) &&
                        a.Adapter is SqlPurchasePriceKeyCommand && b.Adapter is SqlPurchasePriceKeyCommand &&
                        !a.DomainScope.ConflictsWith(b.DomainScope),"not the exact disjoint pair in the common native FIFO");
                    Await("combined visible dependent sums",()=>reverse?ExactMaterials(true):ExactKp());
                    Need(Pending(2),"a SQL acknowledgement escaped the held lock");
                    SwitchHeld(first.Tab);
                    Await("combined visible return",()=>reverse?ExactKp():ExactMaterials(true));
                    Need(Pending(2),"warm return waited for SQL");
                    Console.WriteLine($"WARM_PLAN_PAIR_PENDING reverse={reverse} first={first.Id}:{first.Field} second={second.Id}:{second.Field} held=True two_actual_commands=True both_views_exact=True");
                    }
                }
                finally{tx.Rollback();}
            }

            Program.PumpUntil(()=>Unsafe()||Idle(),"actual pair SQL and authoritative publication");
            Need(!Unsafe()&&History("_scopedUndo").Length==(diagnostic?1:2),"missing individual confirmed own history");
            var confirmed=History("_scopedUndo");
            VerifyReceipt(confirmed[0],first,false);
            var desired=new Dictionary<(long,string),SqlWriteValue>(native);
            desired[(first.Id,first.Field)]=SqlWriteValue.From(first.After);
            if(diagnostic)
            {
                Confirm(desired);
                HistoryAction(true,first);Confirm(native);
                Need(operations.Count==2&&History("_scopedUndo").Length==0,"diagnostic own undo did not restore");
                Console.WriteLine($"WARM_PLAN_DIAGNOSTIC_RESULT first_visible={firstBorrow} sole_own_A_confirmed=True restored=True journal_operations={operations.Count} second_mutation=False feature_pass=False");
                return firstBorrow?0:1;
            }
            VerifyReceipt(confirmed[1],second,false);
            desired[(second.Id,second.Field)]=SqlWriteValue.From(second.After);
            Confirm(desired);
            void HistoryAction(bool undo,Edit edit)
            {
                string from=undo?"_scopedUndo":"_scopedRedo",to=undo?"_scopedRedo":"_scopedUndo";
                int n=History(from).Length;
                var button=(Button)page.FindName(undo?"UndoButton":"RedoButton");
                Need(n>0&&button.IsEnabled,"actual own inverse unavailable");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(()=>Unsafe()||Idle()&&History(from).Length==n-1,"actual "+(undo?"Undo":"Redo"));
                Need(!Unsafe()&&History(to).Length>0&&History(from).Length==n-1,"own inverse did not move exact history");
                VerifyReceipt(History(to)[^1],edit,undo);
                desired[(edit.Id,edit.Field)]=SqlWriteValue.From(undo?edit.Before:edit.After);
                Confirm(desired);
            }
            HistoryAction(true,second);HistoryAction(true,first);
            HistoryAction(false,first);HistoryAction(false,second);
            Show("Estimate");Need(ExactKp(),"confirmed KP total/values differ");
            Show("Materials");Need(ExactMaterials(false),"confirmed Materials amounts differ");
            // Restore the exact fixture through the real own Undo, never via
            // an extra SQL writer. A failed/uncertain run is not replayed.
            HistoryAction(true,second);HistoryAction(true,first);Confirm(native);
            Need(operations.Count==8&&History("_scopedUndo").Length==0,"missing exact own journal chain");
            Console.WriteLine($"WARM_PLAN_PAIR_RESULT reverse={reverse} operations={operations.Count} own_undo_redo=True exact_native=True restored=True pass=True");

            void Gesture(Edit edit)
            {
                var grid=edit.Tab=="Estimate"?kp:materials;
                object row=edit.Tab=="Estimate"?Kp(edit.Id):Mat(edit.Id);
                var column=edit.Tab=="Estimate"?workColumn:planColumn;
                grid.ScrollIntoView(row,column);grid.UpdateLayout();
                var cell=ScopedEnterHarness.VisibleCell(grid,row,column)??throw new InvalidOperationException("Missing mounted cell");
                var text=edit.After.ToString("R",CultureInfo.InvariantCulture);var clock=Stopwatch.StartNew();
                GridEditingChecks.Click(cell,1);
                Need(cell.IsKeyboardFocusWithin&&!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column),"single click lost selection");
                var typed=GridEditingChecks.TypeAtCell(cell,text[..1]);
                var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                Need(typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==text[..1],"first key refused "+edit.Field);
                if(text.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,text[1..]));
                Need(editor!.Text==text,"editor lost literal");
                int commits=0;bool canceled=false;
                void End(object? _,DataGridCellEditEndingEventArgs e)
                {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column)&&e.EditAction==DataGridEditAction.Commit){commits++;canceled|=e.Cancel;}}
                var ready=clock.Elapsed.TotalMilliseconds;grid.CellEditEnding+=End;
                clock.Restart();try{ScopedEnterHarness.Enter(grid);}finally{grid.CellEditEnding-=End;}
                Need(commits==1&&!canceled&&!cell.IsEditing,"Enter did not commit exactly once "+edit.Field);
                Console.WriteLine($"WARM_PLAN_PAIR_INPUT row={edit.Id} field={edit.Field} ready_ms={ready:F1} enter_ms={clock.Elapsed.TotalMilliseconds:F1}");
            }
            void Confirm(IReadOnlyDictionary<(long,string),SqlWriteValue> expected)
            {
                var current=ReadRows();
                Need(expected.Count==current.Count&&expected.All(p=>current.TryGetValue(p.Key,out var value)&&value.Equals(p.Value)),
                    "exact native positions or untouched operand changed");
            }
            void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,Edit edit,bool inverse)
            {
                var cmd=step.Command;var receipt=step.Result.Receipt;
                Need(cmd.Adapter is SqlPurchasePriceKeyCommand&&operations.Add(cmd.Intent.OperationId)&&
                    SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is not null &&
                    receipt.Changes.Count==2&&receipt.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Id==edit.Id)&&
                    receipt.Changes.Count(c=>c.Target.Field==edit.Field&&c.Before.MatchesNative(inverse?edit.After:edit.Before)&&
                        c.After.MatchesNative(inverse?edit.Before:edit.After))==1&&
                    receipt.Changes.Count(c=>c.Target.Field=="formula_"+edit.Field&&c.Before.Equals(c.After))==1,"native own receipt mismatch");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
                sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
                using var r=sql.ExecuteReader();
                Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                    r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&
                    SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"actual journal mismatch");
            }
        }
        return 0;

        Dictionary<(long,string),SqlWriteValue> ReadRows()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            using var sql=new SqlCommand("SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,p.qty,p.price,p.purchase_price,p.work_price,p.formulas, (SELECT COUNT_BIG(*) FROM dbo.procurement pr WHERE pr.position_id=p.id) procurement_count FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id",conn,tx);
            sql.Parameters.AddWithValue("@doc",document);
            var rows=new Dictionary<(long,string),SqlWriteValue>();
            using(var reader=sql.ExecuteReader())
                while(reader.Read())
                {
                    var id=Convert.ToInt64(reader.GetValue(0),CultureInfo.InvariantCulture);
                    for(int i=1;i<reader.FieldCount;i++)
                        rows.Add((id,reader.GetName(i)),SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i)));
                }
            tx.Commit();
            return rows;
        }
    }
    // Diagnostic only: a real unit edit held before SQL ACK, a cancel-only
    // sibling first-key probe, then the actual typed receipt and own inverse.
    // No offer, mirror or writer is synthesized by this test.
    private static int RunIdentityDiagnostic(EstimateView page,string connection,string nonce,int document)
    {
        const long aId=71128,bId=71130;
        const string oldUnit="\u0448\u0442",newUnit="\u043a\u043e\u043c\u043f\u043b";
        var expectedGuid=Guid.Parse("109ea2c1-6273-4dd7-b0f4-a0b76c7df2b2");
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" && document==30072 &&
            new SqlConnectionStringBuilder(connection).InitialCatalog=="GmcSmetaPilot_Test_Dot_PosPairJ_20261225" &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var actualGuid) && actualGuid==expectedGuid &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")=="f326e12e0f2a4024901031df80a1c7b8" &&
            Environment.GetEnvironmentVariable("GMC_COST_EPOCH")=="57ab76e5-6d98-4d54-9706-54146e706552", "exact fresh identity diagnostic fixture required");
        object? State(string name)=>Member(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true;
        var session=(Guid)(State("_scopedSession")??throw new InvalidOperationException("Missing actual session"));
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
        void Show(string name)
        {
            ((RadioButton)page.FindName(name+"ModeTab")).IsChecked=true;
            Program.PumpUntil(()=>Unsafe()||Idle()&&Equals(State("_visibleEstimateMode"),name.ToLowerInvariant()),"identity warm "+name);
            Need(!Unsafe()&&Idle(),"identity warm owner unavailable");
            page.UpdateLayout();
        }
        var kp=(DataGrid)page.FindName("EstimateGrid");
        Show("Materials");
        var materials=((EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child).MaterialsGrid;
        Show("Estimate");
        EditableEstimateRow Kp(long id)=>kp.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem);
        EstimateView.MaterialsRow Mat(long id)=>materials.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==id&&!r.IsSystemHeader);
        var a=Kp(aId);var b=Mat(bId);var ma=Mat(aId);
        var before=ReadRows();
        Need(JournalCount()==0&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0,"identity fixture already used; no replay");
        Need(State("_estimate") is EstimateDocument {ContractId:30072,SmrMode:"pos",Locked:false} parent &&
            parent.PositionsInOrder.Count==47&&State("OrdinaryEstimateMoneyOwner") is true&&State("SharedSaleLayout") is true &&
            State("_scopedCursor") is SqlWriteFeedCursor floor&&State("_scopedMaterialsCursor") is SqlWriteFeedCursor mfloor &&
            floor.IsSameCompletedCheckpoint(mfloor)&&ReferenceEquals(floor,State("_scopedIdentityCursor")) &&
            State("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal {EstimateCells:true} identity &&
            identity.Owner is {Kind:"kp",Locked:false,CompanyId:null,StageOf:null,BaseContractId:null,AgreementId:null} &&
            identity.Rows.TryGetValue(aId,out var ar)&&identity.Rows.ContainsKey(bId)&&!identity.HasChildren(aId)&&!identity.HasChildren(bId)&&
            ar.Unit.MatchesNative(oldUnit)&&ar.Manual.Value is null&&ar.Parent is null&&ar.StageSource is null &&
            !a.IsVirtual&&!a.IsSystem&&!a.IsGroup&&!a.IsSub&&!a.IsAreaSummary&&!a.OutOfKp&&a.Unit==oldUnit&&ma.Unit==oldUnit&&
            ma.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} &&
            b.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,Qty:2m} &&
            !b.HasChildren&&!b.HasFact&&!b.IsSub&&!b.IsGroup&&!ma.HasChildren&&!ma.HasFact&&!ma.IsSub&&!ma.IsGroup&&
            before[(aId,"unit")].MatchesNative(oldUnit)&&before[(bId,"unit")].MatchesNative(oldUnit)&&
            before[(aId,"area_manual")].Value is null&&before[(bId,"area_manual")].Value is null&&
            before[(aId,"procurement_count")].MatchesNative(0L)&&before[(bId,"procurement_count")].MatchesNative(0L)&&
            before[(bId,"qty")].MatchesNative(2d)&&before[(aId,"catalog_item_id")].Equals(ar.Catalog),
            "exact ordinary unfiltered unit/quantity root pair unavailable");
        // Resolve the already mounted authoritative objects; no new native
        // basis or command is manufactured to make the diagnostic pass.
        var retainedIdentity=(SqlEstimateIdentityOriginal)State("_scopedEstimateIdentity")!;
        var retainedFloor=(SqlWriteFeedCursor)State("_scopedCursor")!;
        var retainedMaterials=State("_materialsData");var retainedNumbers=State("_scopedMaterialsCells");
        var materialGridSource=materials.ItemsSource;var kpGridSource=kp.ItemsSource;var aSource=a.Source;var maSource=ma.Source;var bSource=b.Source;
        object? burst=null,queue=null;SqlWritePreparedCommand? command=null;
        SqlEstimateIdentityCommand.IndependentRootInput? proof=null;
        bool mirror=false,editorReady=false,switched=false;
        Exception? diagnosticError=null;
        object[] Entries()=>(Member(State("_scopedCellBurst"),"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray()??[];
        bool Pending()=>ReferenceEquals(burst,State("_scopedCellBurst"))&&ReferenceEquals(queue,State("_scopedQueue"))&&
            queue is ContractCellSaveQueue {PendingCount:>0,Blocked:false} && Entries() is [var first] &&
            ReferenceEquals(Member(first,"Command"),command) && Member(first,"Completion") is Task {IsCompleted:false} &&
            History("_scopedUndo").Length==0&&!Unsafe();
        void CaptureHead()
        {
            burst=State("_scopedCellBurst");queue=State("_scopedQueue");
            if(Entries() is [var first] && Member(first,"Command") is SqlWritePreparedCommand head)
            {command=head;proof=SqlEstimateIdentityCommand.IndependentRootInput.Capture(retainedIdentity,head,aId);}
        }
        void Diagnose(string phase)
        {
            var accepted=State("_acceptedCellTab");var navigable=State("NavigableCellTab");var offer=Member(accepted,"CrossNote");
            var first=Entries().SingleOrDefault();var kinds=State("_scopedFeedKinds") as IReadOnlySet<string>;
            var matKinds=State("_materialsFeedKinds") as IReadOnlySet<string>;
            var index=State("_rowViewIndex");var mapped=Member(index,"_byPositionId") as System.Collections.IDictionary;
            bool SameFloor(string key)=>State(key) is SqlWriteFeedCursor cursor && cursor.IsSameCompletedCheckpoint(retainedFloor);
            SqlScopedNumericCell? Number(string key,long id,string field)=>
                Member(State(key),"Numbers") is IReadOnlyDictionary<(long,string),SqlScopedNumericCell> numbers?numbers.GetValueOrDefault((id,field)):null;
            bool NativePair(long id,string field)=>Number("_scopedCells",id,field) is {} p&&Number("_scopedMaterialsCells",id,field) is {} m&&
                SqlPlainPositionRead.SameIdentity(p.Identity,m.Identity)&&p.FormulaEvidence.Value is null&&m.FormulaEvidence.Value is null&&p.Value.Equals(m.Value);
            bool owner=State("OrdinaryEstimateMoneyOwner") is true&&State("SharedSaleLayout") is true;
            bool money=State("PreparedGroupMoneyReady") is true; // EstimateMoneyCurrent for nonnumeric origin
            Console.WriteLine($"WARM_IDENTITY_DIAG phase={phase} mode={State("_visibleEstimateMode")} pending={Pending()} native_identity={proof is not null} accepted={accepted is not null} navigable={ReferenceEquals(accepted,navigable)&&accepted is not null} same_burst={ReferenceEquals(Member(accepted,"Burst"),burst)&&burst is not null} accepted_row={ReferenceEquals(Member(accepted,"Row"),a)} origin_mode={Member(accepted,"Mode")} navigated={Member(accepted,"Navigated")} offer={offer is not null} offer_native={Member(offer,"Native") is not null} lease={Member(accepted,"BeginOwnMove") is not null} prefix={Member(accepted,"InputPrefix") is not null} image={Member(accepted,"Image") is not null} image_current={Member(accepted,"ImageCurrent") is not null} price_preview={Member(first,"PricePreview") is not null} linked_preview={Member(accepted,"SharedPrice") is not null}");
            Console.WriteLine($"WARM_IDENTITY_DIAG_OWNER phase={phase} ordinary={owner} identity_same={ReferenceEquals(retainedIdentity,State("_scopedEstimateIdentity"))} identity_floor={ReferenceEquals(retainedFloor,State("_scopedIdentityCursor"))} kp_floor={ReferenceEquals(retainedFloor,State("_scopedCursor"))} kp_feed={SameFloor("_scopedFeedCursor")} materials_floor={SameFloor("_scopedMaterialsCursor")} materials_observed={SameFloor("_materialsFeedObserved")} materials_basis={ReferenceEquals(State("_scopedMaterialsCursor"),State("_materialsFeedBasis"))} kinds={kinds is not null&&matKinds is not null&&kinds.SetEquals(matKinds)&&kinds.Contains(SqlSchema32NoteCommand.CommandKind)} material_snapshot={ReferenceEquals(retainedMaterials,State("_materialsData"))&&ReferenceEquals(retainedMaterials,State("_materialsKpPublished"))} native_numbers={ReferenceEquals(retainedNumbers,State("_scopedMaterialsCells"))} kp_rows={ReferenceEquals(kpGridSource,kp.ItemsSource)} mat_rows={ReferenceEquals(materialGridSource,materials.ItemsSource)} kp_mount={mapped?.Contains((int)aId)==true&&ReferenceEquals(mapped[(int)aId],a)} source_ref={ReferenceEquals(aSource,a.Source)&&ReferenceEquals(maSource,ma.Source)&&ReferenceEquals(bSource,b.Source)} native_pair_A={NativePair(aId,"qty")&&NativePair(aId,"price")&&NativePair(aId,"purchase_price")} native_pair_B={NativePair(bId,"qty")&&NativePair(bId,"price")&&NativePair(bId,"purchase_price")}");
            Console.WriteLine($"WARM_IDENTITY_DIAG_MONEY phase={phase} estimate_money_current={money} can_project={Member(burst,"CanProjectEstimateMoney")} preview_active={State("_cellMoneyPreviewActive")} preview_unknown={State("_cellMoneyUnknown")} worker={State("_cellMoneyWorkerRunning")} waiting={State("_cellMoneyWaiting")} edits={Member(State("_cellMoneyEdits"),"Count")} kp_unit_before={a.Unit==oldUnit} kp_unit_after={a.Unit==newUnit} mat_source_before={ma.Unit==oldUnit} mat_mirror_after={ma.PreviewIdentityUnit==newUnit} mat_paint_count={Member(State("_costTabPreviews"),"Count")} B_qty_unchanged={b.PreviewQtyText==b.QtyText}");
        }
        DataGridCell Cell(DataGrid grid,object row,DataGridColumn column)
        {
            grid.ScrollIntoView(row,column);grid.UpdateLayout();
            return ScopedEnterHarness.VisibleCell(grid,row,column)??throw new InvalidOperationException("Missing identity diagnostic cell");
        }
        void Bounded(string label,Func<bool> until)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>until()||Unsafe()||clock.Elapsed>TimeSpan.FromSeconds(4),label);
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL AND p.area_manual IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions c WHERE c.parent_id=p.id)",conn,tx);
                hold.Parameters.AddWithValue("@id",aId);hold.Parameters.AddWithValue("@doc",document);hold.CommandTimeout=5;
                Need(Convert.ToInt64(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==aId,"native A lock not acquired");
                Diagnose("before_A");
                var cell=Cell(kp,a,kp.Columns.Single(c=>c.SortMemberPath=="unit"));
                GridEditingChecks.Click(cell,1);
                var typed=GridEditingChecks.TypeAtCell(cell,newUnit[..1]);
                var edit=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(kp));
                Need(typed.Handled&&edit is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&edit.Text==newUnit[..1],"real identity first key refused");
                TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,edit!,newUnit[1..]));
                Need(edit!.Text==newUnit,"real identity editor lost text");
                var clock=Stopwatch.StartNew();ScopedEnterHarness.Enter(kp);CaptureHead();
                Console.WriteLine($"WARM_IDENTITY_A enter_ms={clock.Elapsed.TotalMilliseconds:F1}");
                Bounded("identity actual A",()=>{CaptureHead();return Pending();});
                Diagnose("A_held_before_switch");
                Need(Pending()&&command?.Adapter is SqlEstimateIdentityCommand,"A not actual typed queue head");
                clock.Restart();((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
                Bounded("identity held switch",()=>Equals(State("_visibleEstimateMode"),"materials")&&materials.IsVisible);
                switched=Equals(State("_visibleEstimateMode"),"materials")&&materials.IsVisible;
                Console.WriteLine($"WARM_IDENTITY_SWITCH switched={switched} held={Pending()} ms={clock.Elapsed.TotalMilliseconds:F1}");
                Diagnose("immediate_after_switch");
                if(switched&&Pending())
                {
                    // Record the actual first-key gate, then cancel; never Enter B.
                    var next=Cell(materials,b,materials.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")=="qty"));
                    try
                    {
                        GridEditingChecks.Click(next,1);
                        var first=GridEditingChecks.TypeAtCell(next,"3");
                        var target=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(materials));
                        editorReady=first.Handled&&target is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&target.Text=="3";
                        Diagnose("B_first_key");
                    }
                    finally{materials.CancelEdit(DataGridEditingUnit.Cell);materials.CancelEdit(DataGridEditingUnit.Row);}
                    Bounded("identity held mirror",()=>ma.PreviewIdentityUnit==newUnit);
                    mirror=Pending()&&ma.PreviewIdentityUnit==newUnit;
                    Diagnose("settled_local_A_held");
                }
            }
            catch(Exception ex){diagnosticError=ex;CaptureHead();}
            finally{tx.Rollback();}
        }
        // Never replay a possibly committed A. Even a failed mirror/probe
        // must settle through the real history and restore by its own inverse.
        Program.PumpUntil(()=>Unsafe()||Idle(),"identity A authoritative publication");
        Need(!Unsafe()&&History("_scopedUndo") is [var own]&&command is not null&&
            ReferenceEquals(own.Command,command),"identity A unresolved or missing actual history; no replay");
        var original=History("_scopedUndo")[0];
        var after=Verify(original,oldUnit,newUnit,before[(aId,"catalog_item_id")]);
        var expected=new Dictionary<(long,string),SqlWriteValue>(before)
            {[(aId,"unit")]=SqlWriteValue.From(newUnit),[(aId,"catalog_item_id")]=after};
        bool confirmed=proof?.Confirmed(original.Result,session)==true;
        bool nativeExact=Same(expected,ReadRows());
        // A KP text history inverse owns the original visible estimate
        // context, not a Materials-origin text lease. Return through the real
        // tab gesture after ACK; never bypass the owner's production guard.
        var originalAdapter=(SqlEstimateIdentityCommand)original.Command.Adapter;
        Console.WriteLine($"WARM_IDENTITY_UNDO phase=before_return mode={State("_visibleEstimateMode")} cost_tab_origin={originalAdapter.IsCostTabRootText} known_own=True journal={JournalCount()} native_confirmed={confirmed} native_exact={nativeExact}");
        Show("Estimate");
        Need(History("_scopedUndo") is [var currentOwn]&&ReferenceEquals(currentOwn.Command,original.Command)&&
            ReferenceEquals(currentOwn.Result,original.Result)&&kp.IsVisible&&Kp(aId).Unit==newUnit,
            "original KP own history changed before inverse");
        var undo=(Button)page.FindName("UndoButton");
        string Status()=>(Window.GetWindow(page)?.FindName("StatusText") as TextBlock)?.Text??"";
        Console.WriteLine($"WARM_IDENTITY_UNDO phase=original owner_mode={State("_visibleEstimateMode")} button_enabled={undo.IsEnabled} idle={Idle()} nested={State("HasNestedCacheActivity")} actual_unit={Kp(aId).Unit==newUnit}");
        Need(undo.IsEnabled,"actual own inverse unavailable on original KP");
        var undoClock=Stopwatch.StartNew();
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==0||undoClock.Elapsed>TimeSpan.FromSeconds(15),"identity actual own inverse");
        Console.WriteLine($"WARM_IDENTITY_UNDO phase=after_click undo={History("_scopedUndo").Length} redo={History("_scopedRedo").Length} idle={Idle()} unsafe={Unsafe()} ms={undoClock.Elapsed.TotalMilliseconds:F1} status={Status()}");
        Need(!Unsafe()&&History("_scopedRedo") is [var inverse]&&History("_scopedUndo").Length==0,
            "identity own inverse did not move exact history");
        var restored=Verify(History("_scopedRedo")[0],newUnit,oldUnit,after);
        Need(restored.Equals(before[(aId,"catalog_item_id")])&&Same(before,ReadRows())&&JournalCount()==2,
            "identity own inverse did not restore exact native rows/catalog and procurement absence");
        Console.WriteLine($"WARM_IDENTITY_DIAGNOSTIC_RESULT switched={switched} native_capture={proof is not null} native_confirmed={confirmed} native_exact={nativeExact} mirror={mirror} sibling_first_key={editorReady} restored=True journal_operations=2 second_mutation=False feature_pass=False");
        if(diagnosticError is not null)throw new InvalidOperationException("Identity diagnostic observation failed; own A restored",diagnosticError);
        Need(confirmed&&nativeExact,"identity native witness not exact; own A restored");
        return 0; // Successful diagnostic, not feature acceptance.

        SqlWriteValue Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,string from,string to,SqlWriteValue priorCatalog)
        {
            var cmd=step.Command;
            Need(cmd.Adapter is SqlEstimateIdentityCommand && SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result) &&
                step.Result.Receipt is {Changes:[var change],GeneratedIdentity:not null} && change.Target==new SqlWriteTarget(SqlWriteEntity.Position,aId,"unit") &&
                change.Before.MatchesNative(from)&&change.After.MatchesNative(to),"identity typed receipt not exact");
            var adapter=(SqlEstimateIdentityCommand)cmd.Adapter;var receipt=step.Result.Receipt!;
            var catalogs=adapter.DecodeProof(receipt.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(cmd.Intent));
            Need(catalogs.Count==1&&catalogs.TryGetValue(aId,out var delta)&&priorCatalog.MatchesNative(delta.Before),"identity generated catalog proof mismatch");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&!r.IsDBNull(4)&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt.Changes)&&
                ((byte[])r.GetValue(4)).SequenceEqual(receipt.GeneratedIdentity!)&&!r.Read(),"identity journal mismatch");
            return SqlWriteValue.From(catalogs[aId].After);
        }
        static bool Same(IReadOnlyDictionary<(long,string),SqlWriteValue> expected,IReadOnlyDictionary<(long,string),SqlWriteValue> current)=>
            expected.Count==current.Count&&expected.All(p=>current.TryGetValue(p.Key,out var value)&&value.Equals(p.Value));
        long JournalCount()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
            return (long)sql.ExecuteScalar()!;
        }
        Dictionary<(long,string),SqlWriteValue> ReadRows()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            using var sql=new SqlCommand("SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,p.name,p.unit,CONVERT(bigint,p.catalog_item_id) catalog_item_id,p.qty,p.price,p.purchase_price,p.work_price,p.area_manual,p.formulas,p.extra_json,p.note,p.cost_note,(SELECT COUNT_BIG(*) FROM dbo.procurement pr WHERE pr.position_id=p.id) procurement_count FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id",conn,tx);
            sql.Parameters.AddWithValue("@doc",document);
            var rows=new Dictionary<(long,string),SqlWriteValue>();
            using(var reader=sql.ExecuteReader())
                while(reader.Read())
                {
                    var id=Convert.ToInt64(reader.GetValue(0),CultureInfo.InvariantCulture);
                    for(int i=1;i<reader.FieldCount;i++)
                        rows.Add((id,reader.GetName(i)),SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i)));
                }
            tx.Commit();return rows;
        }
    }

    // Existing ordinary KP note -> independent Materials quantity with the
    // third (Summary) page genuinely cold. Real routed edits, shared FIFO,
    // own receipt/inverse restoration; never synthesize an offer or mount it.
    private static int RunColdSummaryNotePair(EstimateView page,string connection,string nonce,int document)
    {
        const long aId=71128,bId=71130;
        bool reverse=Environment.GetEnvironmentVariable("GMC_INPUT_COLD_SUMMARY_NOTE_PAIR_REVERSE")=="1";
        bool planPair=Environment.GetEnvironmentVariable("GMC_INPUT_COLD_SUMMARY_UNIT_PLAN_PAIR")=="1";
        bool unitPair=planPair||Environment.GetEnvironmentVariable("GMC_INPUT_COLD_SUMMARY_UNIT_PAIR")=="1";
        string numberField=planPair?"purchase_price":"qty",numberText=planPair?"7":"3";
        double numberBefore=planPair?3d:2d,numberAfter=planPair?7d:3d;
        Need(!unitPair||!reverse,"unit origin is only the exact KP to Materials direction");
        const string oldUnit="\u0448\u0442",newUnit="\u043a\u043e\u043c\u043f\u043b";
        string noteText=unitPair?newUnit:reverse?"S01 cold optional third-tab cost note":"S01 cold optional third-tab note";
        string noteField=unitPair?"unit":reverse?"cost_note":"note",firstTab=reverse?"Materials":"Estimate",secondTab=reverse?"Estimate":"Materials";
        string expectedDb=planPair?"GmcSmetaPilot_Test_Dot_PosPairR_20261226":unitPair?"GmcSmetaPilot_Test_Dot_PosPairP_20261226":reverse?"GmcSmetaPilot_Test_Dot_PosPairO_20261226":"GmcSmetaPilot_Test_Dot_PosPairM_20261226";
        var expectedGuid=Guid.Parse(planPair?"b131e88b-917e-4c10-952e-9b98d714d056":unitPair?"b4978b18-5135-4983-bf6d-43eb1ac42295":reverse?"5ff68f97-d9fe-45b7-a086-241ec818c65e":"64f6d674-781d-4a24-b7b1-6d84d81c12cc");
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" && document==30072 &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==expectedDb &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var actualGuid) && actualGuid==expectedGuid &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==(planPair?"b36b102b0717491c9fb92da111818e6d":unitPair?"ac0f9a15f8e84c6ea29756e2d141fd5b":reverse?"ea8f8258e9e54dcb9af392ee73a122b0":"567991c4846141adab3cb0742f15e3f0") &&
            Environment.GetEnvironmentVariable("GMC_COST_EPOCH")==(planPair?"2da0e59a-8857-4f09-ad9e-18410128c90b":unitPair?"96b2c93e-d860-4edd-b256-f656d9cd4c2c":reverse?"06e10897-43c0-45d3-82c3-e6e3a1043477":"0b880f18-4ee2-4b17-a44b-4983e6961b39"),"exact fresh cold-third disposable fixture required");
        object? State(string name)=>Member(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true;
        bool Cold()=>((Border)page.FindName("SummaryPanel")).Child is null;
        var session=(Guid)(State("_scopedSession")??throw new InvalidOperationException("Missing actual session"));
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
        void Show(string name)
        {
            ((RadioButton)page.FindName(name+"ModeTab")).IsChecked=true;
            Program.PumpUntil(()=>Unsafe()||Idle()&&Equals(State("_visibleEstimateMode"),name.ToLowerInvariant()),"cold-third warm "+name);
            Need(!Unsafe()&&Idle(),"cold-third warm owner unavailable");
            page.UpdateLayout();
        }
        var kp=(DataGrid)page.FindName("EstimateGrid");
        Need(Cold(),"Summary was already mounted");
        Show("Materials");
        var panel=(EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child;
        var materials=panel.MaterialsGrid;
        if(planPair)
        {
            var column=materials.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")=="purchase_price");
            Need(column.Visibility==Visibility.Visible&&!column.IsReadOnly,"actual Materials plan column unavailable");
        }
        Show("Estimate");
        if(planPair)kp.Columns.Single(c=>c.SortMemberPath=="purchase").Visibility=Visibility.Visible;
        EditableEstimateRow Kp(long id)=>kp.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem);
        EstimateView.MaterialsRow Mat(long id)=>materials.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==id&&!r.IsSystemHeader);
        var a=Kp(aId);var b=Mat(bId);var ma=Mat(aId);var kb=Kp(bId);var before=ReadRows();
        Need(Cold()&&JournalCount()==0&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0,"cold-third fixture used or Summary mounted; no replay");
        Need(State("_estimate") is EstimateDocument {ContractId:30072,SmrMode:"pos",Locked:false} parent && parent.PositionsInOrder.Count==47 &&
            State("OrdinaryEstimateMoneyOwner") is true&&State("SharedSaleLayout") is true &&
            State("_scopedCursor") is SqlWriteFeedCursor floor&&State("_scopedMaterialsCursor") is SqlWriteFeedCursor mfloor &&
            floor.IsSameCompletedCheckpoint(mfloor)&&ReferenceEquals(floor,State("_scopedIdentityCursor")) &&
            State("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal {EstimateCells:true} &&
            !a.IsVirtual&&!a.IsSystem&&!a.IsGroup&&!a.IsSub&&!a.IsAreaSummary&&!a.OutOfKp&&a.Note==""&&
            b.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,Qty:2m} &&
            !b.HasChildren&&!b.HasFact&&!b.IsSub&&!b.IsGroup&&before[(aId,noteField)].MatchesNative(unitPair?oldUnit:"")&&
            (!unitPair || a.Unit==oldUnit && ma.Unit==oldUnit && a.Source.AreaManual is null && a.Source.NativeReadValues is not null &&
                ma.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,NativeReadValues:not null} &&
                !ma.HasChildren&&!ma.HasFact&&!ma.IsSub&&!ma.IsGroup&&Area.AutoArea(a.Name,oldUnit).Value is null&&Area.AutoArea(a.Name,newUnit).Value is null)&&
            (!reverse||ma.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} && !ma.HasChildren&&!ma.HasFact&&!ma.IsSub&&!ma.IsGroup&&
                ma.PendingNoteText==""&&!kb.IsVirtual&&!kb.IsSystem&&!kb.IsGroup&&!kb.IsSub&&!kb.IsAreaSummary&&!kb.OutOfKp)&&
            before[(aId,"procurement_count")].MatchesNative(0L)&&before[(bId,"procurement_count")].MatchesNative(0L)&&before[(bId,"qty")].MatchesNative(2d)&&
            (!planPair || b.Source is {Plan:3m,Price:1m}&&kb.Source.PurchasePrice==3m&&before[(bId,"purchase_price")].MatchesNative(3d)),
            "exact cold-third independent native pair unavailable");
        var identity=(SqlEstimateIdentityOriginal)State("_scopedEstimateIdentity")!;
        var aNote=reverse
            ? (Member(State("_scopedMaterialsCells"),"AdditionalText") as IReadOnlyDictionary<(long,string),SqlNoteWriteBaseline>)?.GetValueOrDefault((aId,"cost_note"))
            : (Member(State("_scopedCells"),"Notes") as IReadOnlyDictionary<long,SqlNoteWriteBaseline>)?.GetValueOrDefault(aId);
        var bNative=(Member(State(reverse?"_scopedCells":"_scopedMaterialsCells"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>)?.GetValueOrDefault((bId,numberField));
        Need((unitPair?identity.Rows.TryGetValue(aId,out var originalUnit)&&originalUnit.Unit.Equals(before[(aId,"unit")])&&
                originalUnit.Catalog.Equals(before[(aId,"catalog_item_id")]):aNote is not null&&aNote.OriginalNote.Equals(before[(aId,noteField)]))&&
            bNative is {FormulaEvidence.Value:null}&&bNative.Field==(planPair?SqlPositionNumericField.PurchasePrice:SqlPositionNumericField.Quantity)&&
            bNative.Value.MatchesNative(numberBefore),"actual displayed native identity/number originals missing");
        // A plan is not a contractual money operand. Its exact old KP frame
        // remains canonical; Materials cost/group/tiles use the same domain calculator.
        var parentImage=(EstimateDocument)State("_estimate")!;
        var post=planPair?parentImage:EstimateEditPreview.TryCreate(parentImage,[new(checked((int)bId),"qty","3")])
            ??throw new InvalidOperationException("No canonical independent quantity oracle");
        var data=(CostMaterialsData)State("_materialsData")!;
        var positions=data.Positions.Select(p=>p.Id!=bId?p:planPair?p with{Plan=7m}:p with{Qty=3m}).ToArray();
        var expectedB=positions.Single(p=>p.Id==bId);
        var tiles=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(positions),data.TransportAmount,data.TransportCost);
        var systemCounts=MaterialsTileTotals.CountBySystem(positions).BySystem;
        var systemId=positions.Single(p=>p.Id==bId).SystemId;
        var group=systemCounts[systemId];
        (bool Visible,bool Note,bool Qty,bool Sale,bool Cost,bool GroupSale,bool GroupCost,bool GroupMargin,
            bool TileRev,bool TileCost,bool TileMargin,bool HintVisible,bool HintTotal) MaterialDetail()
        {
            var row=Mat(bId);var header=row.Parent;
            return (materials.IsVisible,unitPair?Mat(aId).PreviewIdentityUnit==noteText:!reverse||Mat(aId).PendingNoteText==noteText,
                row.PreviewQtyText==GmcSmeta.Core.NumberText.QtyText(expectedB.Qty)&&(!planPair||row.PendingCostText==Money.Format(7m)),
                row.PendingAmountText==Money.Format(Money.Amount(expectedB.Qty,expectedB.Price)),
                row.PendingPurchaseAmount==Money.Format(Money.Amount(expectedB.Qty,expectedB.Plan??0m)),
                header is {IsSystemHeader:true} && header.SystemId==systemId && header.PendingAmountText==Money.Format(group.Rev),
                header is {IsSystemHeader:true} && header.SystemId==systemId && header.PendingPurchaseAmount==(group.Cost==0m?"":Money.Format(Money.Round2(group.Cost))),
                header is {IsSystemHeader:true} && header.SystemId==systemId && header.PendingMarginText==(group.Cost==0m?"":Money.Format(Money.Round2(group.Cov-group.Cost))),
                panel.MatTileRevValue.Text==Money.Format(tiles.Rev),panel.MatTileCostValue.Text==Money.Format(tiles.Cost),
                tiles.Cov==0m?panel.MatTileMarginValue.Text=="-":
                    panel.MatTileMarginValue.Text.Contains(Money.Format(tiles.Cov-tiles.Cost),StringComparison.Ordinal)&&
                    panel.MatTileMarginValue.Text.Contains(((tiles.Cov-tiles.Cost)/tiles.Cov*100m).ToString("0.0",Ru)+"%",StringComparison.Ordinal),
                panel.MatContractPreview.Visibility==Visibility.Visible,panel.MatContractPreview.Text.Contains(Money.Format(post.Totals.Total),StringComparison.Ordinal));
        }
        bool ExactMaterials()
        {
            var d=MaterialDetail();
            return d.Visible&&d.Note&&d.Qty&&d.Sale&&d.Cost&&d.TileRev&&d.TileCost&&
                (planPair?!d.HintVisible&&!d.HintTotal:d.HintVisible&&d.HintTotal)&&
                (!reverse&&!unitPair||d.GroupSale&&d.GroupCost&&d.GroupMargin&&d.TileMargin);
        }
        void LogMaterialDetail()
        {
            var d=MaterialDetail();var accepted=State("_acceptedCellTab");
            Console.WriteLine($"COLD_SUMMARY_NOTE_MATERIAL_DETAIL reverse={reverse} visible={d.Visible} note={d.Note} qty={d.Qty} row_sale={d.Sale} row_cost={d.Cost} group_sale={d.GroupSale} group_cost={d.GroupCost} group_margin={d.GroupMargin} tile_rev={d.TileRev} tile_cost={d.TileCost} tile_margin={d.TileMargin} hint_visible={d.HintVisible} hint_total={d.HintTotal} accepted_image={Member(accepted,"Image") is not null} return_lease={Member(accepted,"MaterialsOriginReturn") is not null} note_slots={Member(State("_materialsSalePreviews"),"Count")}");
        }
        bool ExactKp()=>kp.IsVisible&&(unitPair?Kp(aId).Unit==newUnit:Kp(aId).Note==(reverse?"":noteText))&&
            Kp(bId).PreviewQtyText==EstimateVisualPolicy.Quantity(expectedB.Qty)&&(!planPair||Kp(bId).PreviewPurchaseText==EstimateVisualPolicy.Money(7m))&&
            ((TextBlock)page.FindName("TotalText")).Text==post.Totals.Total.ToString("N2",Ru)&&(!unitPair||
                Kp(bId).DisplayAmountText==EstimateVisualPolicy.Money(post.PositionsInOrder.Single(r=>r.Id==bId).Amount)&&
                kp.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==systemId).DisplayAmountText==
                    EstimateVisualPolicy.Money(post.Rows.Single(r=>r.IsSystem&&r.SystemId==systemId).Amount));
        bool AVisible()=>unitPair?Kp(aId).Unit==newUnit&&Mat(aId).PreviewIdentityUnit==newUnit:reverse?Mat(aId).PendingNoteText==noteText:Kp(aId).Note==noteText;
        var firstGrid=reverse?materials:kp;var secondGrid=reverse?kp:materials;
        object FirstRow()=>reverse?Mat(aId):Kp(aId);
        object SecondRow()=>reverse?Kp(bId):Mat(bId);
        var firstColumn=reverse?materials.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")=="cost_note"):kp.Columns.Single(c=>c.SortMemberPath==noteField);
        var secondColumn=reverse?kp.Columns.Single(c=>c.SortMemberPath=="qty"):materials.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")==numberField);
        Show(firstTab);
        Need(Cold(),"optional third page opened before first input");
        object? burst=null,queue=null;SqlWritePreparedCommand? firstCommand=null,secondCommand=null;
        SqlEstimateIdentityCommand.IndependentRootInput? firstProof=null,secondProof=null;
        bool offer=false,switched=false,bEditor=false,pairHeld=false,mathMaterials=false,mathKp=false,coldHeld=true;
        Exception? observation=null;
        object[] Entries()=>(Member(State("_scopedCellBurst"),"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray()??[];
        void Capture()
        {
            burst=State("_scopedCellBurst");queue=State("_scopedQueue");var entries=Entries();
            if(entries.Length>0&&Member(entries[0],"Command") is SqlWritePreparedCommand head)
            {firstCommand=head;firstProof=unitPair?SqlEstimateIdentityCommand.IndependentRootInput.Capture(identity,head,aId):
                SqlEstimateIdentityCommand.IndependentRootInput.Capture(identity,head,aId,note:aNote);}
            if(entries.Length==2&&Member(entries[1],"Command") is SqlWritePreparedCommand tail)
            {secondCommand=tail;secondProof=SqlEstimateIdentityCommand.IndependentRootInput.Capture(identity,tail,bId,bNative);}
        }
        bool Pending(int count)=>ReferenceEquals(burst,State("_scopedCellBurst"))&&ReferenceEquals(queue,State("_scopedQueue"))&&
            queue is ContractCellSaveQueue {PendingCount:>0,Blocked:false} && Entries() is {} entries&&entries.Length==count&&
            ReferenceEquals(Member(entries[0],"Command"),firstCommand) && (count==1||ReferenceEquals(Member(entries[1],"Command"),secondCommand))&&
            entries.All(e=>Member(e,"Completion") is Task {IsCompleted:false})&&History("_scopedUndo").Length==0&&!Unsafe();
        void Bounded(string label,Func<bool> until)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>until()||Unsafe()||clock.Elapsed>TimeSpan.FromSeconds(4),label);
        }
        DataGridCell Cell(DataGrid grid,object row,DataGridColumn column)
        {
            grid.ScrollIntoView(row,column);grid.UpdateLayout();
            return ScopedEnterHarness.VisibleCell(grid,row,column)??throw new InvalidOperationException("Missing cold-third cell");
        }
        bool FirstKey(DataGridCell cell,DataGrid grid,string text)
        {
            GridEditingChecks.Click(cell,1);
            var typed=GridEditingChecks.TypeAtCell(cell,text[..1]);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            if(!typed.Handled||editor is not {IsKeyboardFocusWithin:true,IsReadOnly:false}||editor.Text!=text[..1])return false;
            if(text.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor,text[1..]));
            return editor.Text==text;
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions c WHERE c.parent_id=p.id)",conn,tx);
                hold.Parameters.AddWithValue("@id",aId);hold.Parameters.AddWithValue("@doc",document);hold.CommandTimeout=5;
                Need(Convert.ToInt64(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==aId,"native A lock not acquired");
                Need(FirstKey(Cell(firstGrid,FirstRow(),firstColumn),firstGrid,noteText),"actual note editor unavailable");
                var clock=Stopwatch.StartNew();ScopedEnterHarness.Enter(firstGrid);Capture();
                Bounded("cold third A head",()=>{Capture();return Pending(1);});
                var acceptedOffer=Member(State("_acceptedCellTab"),"CrossNote");
                offer=Pending(1)&&firstProof is not null&&acceptedOffer is not null&&AVisible()&&(!unitPair||Member(acceptedOffer,"UnitOrigin") is not null);
                coldHeld &= Cold();
                Console.WriteLine($"COLD_SUMMARY_NOTE_A held={Pending(1)} native={firstProof is not null} offer={offer} cold={Cold()} enter_ms={clock.Elapsed.TotalMilliseconds:F1}");
                if(Pending(1))
                {
                    clock.Restart();((RadioButton)page.FindName(secondTab+"ModeTab")).IsChecked=true;
                    Bounded("cold third switch",()=>Equals(State("_visibleEstimateMode"),secondTab.ToLowerInvariant())&&secondGrid.IsVisible);
                    switched=Equals(State("_visibleEstimateMode"),secondTab.ToLowerInvariant())&&secondGrid.IsVisible&&Pending(1);
                    coldHeld &= Cold();
                    Console.WriteLine($"COLD_SUMMARY_NOTE_SWITCH held={switched} cold={Cold()} ms={clock.Elapsed.TotalMilliseconds:F1}");
                }
                if(switched)
                {
                    try
                    {
                        clock.Restart();bEditor=FirstKey(Cell(secondGrid,SecondRow(),secondColumn),secondGrid,numberText);
                        Console.WriteLine($"COLD_SUMMARY_NOTE_B first_key={bEditor} cold={Cold()} ready_ms={clock.Elapsed.TotalMilliseconds:F1}");
                        if(bEditor&&offer&&Pending(1)&&Cold())
                        {
                            clock.Restart();ScopedEnterHarness.Enter(secondGrid);var enqueueMs=clock.Elapsed.TotalMilliseconds;Capture();
                            Bounded("cold third B accepted",()=>{Capture();return Pending(2);});
                            pairHeld=Pending(2)&&firstProof is not null&&secondProof is not null&&firstProof.CanPrecede(secondProof)&&
                                (!planPair||secondCommand?.Adapter is SqlPurchasePriceKeyCommand {Field:SqlPositionNumericField.PurchasePrice,IsOrdinaryInputLiteral:true,IsDirectMaterialsPurchasePrice:true,IsIndependentLiteralPrice:true});
                            Bounded("cold third destination sums",()=>(reverse?ExactKp():ExactMaterials())||!Pending(2));
                            if(reverse)mathKp=Pending(2)&&ExactKp();else mathMaterials=Pending(2)&&ExactMaterials();
                            if(planPair)LogMaterialDetail();
                            coldHeld &= Cold();
                            Console.WriteLine($"COLD_SUMMARY_NOTE_PAIR reverse={reverse} held={pairHeld} material_sums={mathMaterials} kp_sums={mathKp} cold={Cold()} B_enqueue_ms={enqueueMs:F1} B_enter_ms={clock.Elapsed.TotalMilliseconds:F1}");
                            if(reverse?mathKp:mathMaterials)
                            {
                                ((RadioButton)page.FindName(firstTab+"ModeTab")).IsChecked=true;
                                Bounded("cold third original return",()=>(reverse?ExactMaterials():ExactKp())||!Pending(2));
                                if(reverse)mathMaterials=Pending(2)&&ExactMaterials();else mathKp=Pending(2)&&ExactKp();
                                if(planPair)Console.WriteLine($"COLD_SUMMARY_PLAN_KP_RETURN held={Pending(2)} mode={State("_visibleEstimateMode")} visible={kp.IsVisible} unit={Kp(aId).Unit==newUnit} plan={Kp(bId).PreviewPurchaseText==EstimateVisualPolicy.Money(7m)} qty={Kp(bId).PreviewQtyText==EstimateVisualPolicy.Quantity(expectedB.Qty)} row={Kp(bId).DisplayAmountText==EstimateVisualPolicy.Money(post.PositionsInOrder.Single(r=>r.Id==bId).Amount)} section={kp.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==systemId).DisplayAmountText==EstimateVisualPolicy.Money(post.Rows.Single(r=>r.IsSystem&&r.SystemId==systemId).Amount)} total={((TextBlock)page.FindName("TotalText")).Text==post.Totals.Total.ToString("N2",Ru)}");
                                coldHeld &= Cold();
                                if(reverse)LogMaterialDetail();
                            }
                            Console.WriteLine($"COLD_SUMMARY_NOTE_PENDING reverse={reverse} kp_sums={mathKp} material_sums={mathMaterials} cold={Cold()} held={Pending(2)}");
                        }
                    }
                    finally{if(GridEditInteraction.HasPendingEdit(secondGrid)){secondGrid.CancelEdit(DataGridEditingUnit.Cell);secondGrid.CancelEdit(DataGridEditingUnit.Row);}}
                }
            }
            catch(Exception ex){observation=ex;Capture();}
            finally{tx.Rollback();}
        }
        // Never replay: restore every known actual accepted own operation,
        // even when an independent editor or display refused.
        Program.PumpUntil(()=>Unsafe()||Idle(),"cold third authoritative publication");
        var history=History("_scopedUndo");
        Need(!Unsafe()&&history.Length is 1 or 2&&firstCommand is not null&&ReferenceEquals(history[0].Command,firstCommand)&&
            (history.Length==1?secondCommand is null:ReferenceEquals(history[1].Command,secondCommand)),"unknown or missing own receipt; no replay");
        var expected=new Dictionary<(long,string),SqlWriteValue>(before);var ops=new HashSet<Guid>();
        SqlWriteValue? changedCatalog=null;
        changedCatalog=Verify(history[0],aId,noteField,before[(aId,noteField)],SqlWriteValue.From(noteText));
        expected[(aId,noteField)]=SqlWriteValue.From(noteText);
        if(unitPair)expected[(aId,"catalog_item_id")]=changedCatalog??throw new InvalidOperationException("Actual unit catalog proof missing");
        bool aConfirmed=firstProof?.Confirmed(history[0].Result,session)==true,bConfirmed=false;
        if(history.Length==2)
        {
            Verify(history[1],bId,numberField,SqlWriteValue.From(numberBefore),SqlWriteValue.From(numberAfter));
            expected[(bId,numberField)]=SqlWriteValue.From(numberAfter);bConfirmed=secondProof?.Confirmed(history[1].Result,session)==true;
        }
        bool nativeExact=Same(expected,ReadRows());
        if(history.Length==2)
        {
            Undo(secondTab,history[1],1,bId,numberField,SqlWriteValue.From(numberAfter),SqlWriteValue.From(numberBefore));
            expected[(bId,numberField)]=SqlWriteValue.From(numberBefore);
            Need(Same(expected,ReadRows()),"number own inverse changed A text/catalog or native peer");
        }
        Undo(firstTab,history[0],0,aId,noteField,SqlWriteValue.From(noteText),before[(aId,noteField)]);
        Need(Same(before,ReadRows())&&JournalCount()==history.Length*2&&ops.Count==history.Length*2,"exact original values not restored");
        bool pass=offer&&switched&&bEditor&&pairHeld&&mathMaterials&&mathKp&&coldHeld&&Cold()&&aConfirmed&&bConfirmed&&nativeExact&&history.Length==2;
        Console.WriteLine($"COLD_SUMMARY_NOTE_RESULT unit_pair={unitPair} plan_pair={planPair} reverse={reverse} offer={offer} switch={switched} editor={bEditor} pair_held={pairHeld} materials={mathMaterials} kp={mathKp} summary_cold={coldHeld&&Cold()} receipts={history.Length} restored=True journal_operations={ops.Count} feature_pass={pass}");
        if(observation is not null)throw new InvalidOperationException("Cold third observation failed; known own writes restored",observation);
        return pass?0:1;

        void Undo(string tab,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) own,int count,long id,string field,SqlWriteValue from,SqlWriteValue to)
        {
            Show(tab);
            var old=History("_scopedUndo");
            Need(old.Length==count+1&&ReferenceEquals(old[^1].Command,own.Command)&&ReferenceEquals(old[^1].Result,own.Result),"exact own inverse context changed");
            var button=(Button)page.FindName("UndoButton");
            Need(button.IsEnabled,"actual own inverse unavailable");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==count,"actual cold third own inverse");
            Need(!Unsafe()&&History("_scopedRedo").Length>0&&History("_scopedUndo").Length==count,"actual own inverse refused");
            Verify(History("_scopedRedo")[^1],id,field,from,to);
        }
        SqlWriteValue? Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,long id,string field,SqlWriteValue from,SqlWriteValue to)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            Need(ops.Add(cmd.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is not null&&
                receipt.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Id==id)&&
                receipt.Changes.Count(c=>c.Target.Field==field&&c.Before.Equals(from)&&c.After.Equals(to))==1&&
                (field=="note"?cmd.Adapter is SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true}&&receipt.Changes.Count==1:
                 field=="cost_note"?cmd.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true}&&receipt.Changes.Count==1:
                 field=="unit"?cmd.Adapter is SqlEstimateIdentityCommand && receipt is {Changes.Count:1,GeneratedIdentity:not null}:
                 cmd.Adapter is SqlPurchasePriceKeyCommand numeric&&numeric.Field==(planPair?SqlPositionNumericField.PurchasePrice:SqlPositionNumericField.Quantity)&&
                    receipt.Changes.Count==2&&receipt.Changes.Count(c=>c.Target.Field=="formula_"+numberField&&c.Before.Equals(c.After))==1),"actual typed receipt mismatch");
            SqlWriteValue? catalogAfter=null;
            if(field=="unit")
            {
                var adapter=(SqlEstimateIdentityCommand)cmd.Adapter;var catalogs=adapter.DecodeProof(receipt!.GeneratedIdentity!,new(cmd.Intent));
                var prior=from.Equals(before[(aId,"unit")])?before[(aId,"catalog_item_id")]:changedCatalog;
                Need(catalogs.Count==1&&catalogs.TryGetValue(id,out var delta)&&prior?.MatchesNative(delta.Before)==true,"actual unit catalog preimage mismatch");
                catalogAfter=SqlWriteValue.From(catalogs[id].After);
            }
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&
                (field!="unit"||!r.IsDBNull(4)&&((byte[])r.GetValue(4)).SequenceEqual(receipt.GeneratedIdentity!))&&!r.Read(),"actual journal mismatch");
            return catalogAfter;
        }
        static bool Same(IReadOnlyDictionary<(long,string),SqlWriteValue> expected,IReadOnlyDictionary<(long,string),SqlWriteValue> current)=>
            expected.Count==current.Count&&expected.All(p=>current.TryGetValue(p.Key,out var value)&&value.Equals(p.Value));
        long JournalCount()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
            return (long)sql.ExecuteScalar()!;
        }
        Dictionary<(long,string),SqlWriteValue> ReadRows()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            using var sql=new SqlCommand("SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,p.name,p.unit,CONVERT(bigint,p.catalog_item_id) catalog_item_id,p.qty,p.price,p.purchase_price,p.work_price,p.area_manual,p.formulas,p.extra_json,p.note,p.cost_note,(SELECT COUNT_BIG(*) FROM dbo.procurement pr WHERE pr.position_id=p.id) procurement_count FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id",conn,tx);
            sql.Parameters.AddWithValue("@doc",document);
            var rows=new Dictionary<(long,string),SqlWriteValue>();
            using(var reader=sql.ExecuteReader())
                while(reader.Read())
                {
                    var id=Convert.ToInt64(reader.GetValue(0),CultureInfo.InvariantCulture);
                    for(int i=1;i<reader.FieldCount;i++)
                        rows.Add((id,reader.GetName(i)),SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i)));
                }
            tx.Commit();return rows;
        }
    }

}
