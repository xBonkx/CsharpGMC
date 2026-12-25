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
}
