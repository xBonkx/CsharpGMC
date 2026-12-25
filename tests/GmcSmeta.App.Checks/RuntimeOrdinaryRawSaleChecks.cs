using System.Collections;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A deliberately narrow diagnostic on the reviewed fresh disposable SQL fixture.
// Real UI only: no admission call, no draft/receipt injection, no DML or retry.
internal static class RuntimeOrdinaryRawSaleChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static bool Absent=>Environment.GetEnvironmentVariable("GMC_INPUT_ORDINARY_RAW_SALE_ABSENT")=="1";
    private static string Database=>Absent?"GmcSmetaPilot_Test_Dot_RawSaleAbsent_20261225":"GmcSmetaPilot_Test_Dot_RawSale_20261225";
    private static Guid DatabaseGuid=>Guid.Parse(Absent?"0d05a69b-e835-4376-bf3d-b9a6371c4014":"3d541557-b85d-4854-b650-dbeea58b8661");
    private static Guid Epoch=>Guid.Parse(Absent?"46d0cd27-2893-4449-a933-031f53276541":"0fbae050-9ff0-4bd0-afbb-5fd80c0be78b");
    private static string Deployment=>Absent?"c095c33b4a5043cf9f87f870e82bccbb":"31783fc0838e45eaa5fbf80275aaaa8b";
    private const int Document=40075;
    private const long Object=30021,SystemId=52991,A=81362,B=81363;
    private const double Lower=2.67499951d,Higher=2.67500049d;
    private const string Input="2.67500049";
    private static readonly string[] Tabs=["Estimate","Materials","Summary"];
    private static readonly SqlWriteTarget Price=new(SqlWriteEntity.Position,A,"price");

    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("ORDINARY_RAW_SALE: "+why);
    }
    private static bool Same(object? before,object? after)=>before is byte[] bytes?
        after is byte[] now && bytes.AsSpan().SequenceEqual(now):SqlWriteValue.From(before).MatchesNative(after);

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_ORDINARY_RAW_SALE")=="1" &&
            Environment.GetEnvironmentVariable("GMC_S01_DIAGNOSTIC_CASE_ID") is null &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==Database && document==Document &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid) && guid==DatabaseGuid &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only the reviewed RawSale disposable fixture with normal (diagnostic key absent) activation");
        Console.WriteLine($"RAW_SALE_ACTIVATION normal=true diagnostic_key_absent=true tagged_round_rows_absent={Absent}");
        object? State(string name)=>Member(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true;
        Need(State("_scopedCursor") is SqlWriteFeedCursor floor && floor.ProtocolEpoch==Epoch && !floor.IsPartial,
            "exact installed native opening checkpoint missing");
        var session=(Guid)(State("_scopedSession")??throw new InvalidOperationException("Missing actual session"));
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
        Need(Idle()&&!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0,"fresh editor/history required");
        var baseline=ReadNative(connection,nonce);
        Need(Same(baseline[(A,"price")],Lower)&&Same(baseline[(B,"price")],Lower),"seed price does not match both lower raw bits; no replay");
        var upper=new Dictionary<(long,string),object?>(baseline){[(A,"price")]=Higher};
        bool NativeExact(Dictionary<(long,string),object?> expected,string phase)
        {
            var actual=ReadNative(connection,nonce);
            bool exact=actual.Count==expected.Count&&expected.All(p=>actual.TryGetValue(p.Key,out var value)&&Same(p.Value,value));
            Console.WriteLine($"RAW_SALE_NATIVE phase={phase} A={actual[(A,"price")]:R} B={actual[(B,"price")]:R} exact_all_fields={exact}");
            return exact;
        }

        EstimateMaterialsPanel Mat()=>(EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child;
        EstimateSummaryPanel Sum()=>(EstimateSummaryPanel)((Border)page.FindName("SummaryPanel")).Child;
        DataGrid Grid(string tab)=>tab switch{"Estimate"=>(DataGrid)page.FindName("EstimateGrid"),"Materials"=>Mat().MaterialsGrid,_=>Sum().SummaryGrid};
        object Row(string tab,long id)=>tab switch
        {
            "Estimate"=>Grid(tab).Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem&&!r.IsSub),
            "Materials"=>Grid(tab).Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsSub),
            _=>Grid(tab).Items.OfType<EstimateView.SummaryRow>().Single(r=>r.Kind=="pos"&&!r.IsWork&&!r.IsTransport&&r.MemberIds.SequenceEqual([id])&&r.PositionId==id)
        };
        DataGridColumn PriceColumn(string tab)=>Grid(tab).Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
            (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)=="price" ||
             RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")=="price"));
        DataGridColumn AmountColumn(string tab)=>Grid(tab).Columns.Single(c=>c.Visibility==Visibility.Visible&&
            (tab=="Estimate"?c.SortMemberPath=="sum":tab=="Summary"?c.SortMemberPath=="m_msell":
                c is DataGridTextColumn {Binding:Binding {Path.Path:"PendingAmountText"}}));
        string RowText(object row)=>row switch
        {
            EditableEstimateRow kp=>kp.DisplayAmountText,
            EstimateView.MaterialsRow m=>m.PendingAmountText,
            EstimateView.SummaryRow s=>s.ShownMoney.Value.MSellText,
            _=>throw new InvalidOperationException("Not a native visible material row")
        };
        static IEnumerable<string> VisibleText(DependencyObject? element)
        {
            if(element is null)yield break;
            if(element is TextBlock {IsVisible:true} label)yield return label.Text;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)
                foreach(var text in VisibleText(VisualTreeHelper.GetChild(element,i)))yield return text;
        }
        static bool MoneyText(string? text,decimal wanted)=>text==Money.Format(wanted) ||
            text==wanted.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));

        // The first presented frame in each normal tab must actually come
        // from the native opening publication, not a late raw witness or the
        // coincidentally equal display decimal. A Summary loan may rebind
        // the immutable opening owner at its same completed checkpoint.
        var normalOpening=new Dictionary<string,bool>(StringComparer.Ordinal);
        bool OpeningMatch<TRow>(OrdinarySalePublication<TRow>? publication,object image,SqlWriteFeedCursor cursor,
            TRow first,TRow control,bool high,OrdinarySaleEvidence? mountedA=null,OrdinarySaleEvidence? mountedB=null,
            bool checkMounted=false) where TRow:class
        {
            if(publication is null || Member(publication,"openingOwner") is not OrdinarySaleOpeningOwner stamp ||
                !stamp.Valid || stamp.ContractId!=Document || stamp.ObjectId!=Object || stamp.Form!="kp" ||
                stamp.Nonce!=nonce || (Absent?stamp.Rule.Explicit is not null:stamp.Rule.Explicit is not false) ||
                publication.For(image,cursor,first) is not {} a || publication.For(image,cursor,control) is not {} b)
                return false;
            return a.MatchesRaw(Document,SystemId,A,1d,high?Higher:Lower) &&
                b.MatchesRaw(Document,SystemId,B,1d,Lower) &&
                (!checkMounted || ReferenceEquals(a,mountedA)&&ReferenceEquals(b,mountedB));
        }
        bool FirstOpening(string tab,object first,object control,bool high)
        {
            if(normalOpening.TryGetValue(tab,out bool already))return already;
            bool exact=false;
            if(tab=="Estimate" && first is EditableEstimateRow ea && control is EditableEstimateRow eb &&
                State("_estimate") is EstimateDocument doc && State("_scopedCursor") is SqlWriteFeedCursor ec)
                exact=OpeningMatch(OrdinarySalePublication<EstimateRow>.OpeningPublicationFor(doc,ec),doc,ec,
                    ea.Source,eb.Source,high,Member(ea,"_ordinarySaleDisplay") as OrdinarySaleEvidence,
                    Member(eb,"_ordinarySaleDisplay") as OrdinarySaleEvidence,checkMounted:true);
            else if(tab=="Materials" && first is EstimateView.MaterialsRow {Source:{} ma} am &&
                control is EstimateView.MaterialsRow {Source:{} mb} bm &&
                State("_materialsData") is CostMaterialsData materials && State("_scopedMaterialsCursor") is SqlWriteFeedCursor mc)
                exact=OpeningMatch(OrdinarySalePublication<CostMaterialsPosition>.OpeningPublicationFor(materials,mc),materials,mc,
                    ma,mb,high,am.OrdinarySaleDisplay,bm.OrdinarySaleDisplay,checkMounted:true);
            else if(tab=="Summary" && State("_costSummaryData") is CostSummaryData summary &&
                State("_scopedSummaryCursor") is SqlWriteFeedCursor sc &&
                State("_summaryOrdinarySales") is ValueTuple<string,OrdinarySalePublication<CostSummaryRow>> bound &&
                bound.Item1==nonce)
                exact=OpeningMatch(bound.Item2,summary,sc,summary.Rows.Single(row=>row.Id==A),
                    summary.Rows.Single(row=>row.Id==B),high);
            normalOpening.Add(tab,exact);
            Console.WriteLine($"RAW_SALE_NORMAL_OPENING tab={tab} opening_exact={exact} high={high} diagnostic_key_absent=true");
            return exact;
        }
        bool Frame(string tab,bool high,string phase)
        {
            var grid=Grid(tab);var col=AmountColumn(tab);var a=Row(tab,A);var b=Row(tab,B);
            var expectedA=high?2.68m:2.67m;
            string av=RowText(a),bv=RowText(b);
            var ac=ScopedEnterHarness.VisibleCell(grid,a,col);var bc=ScopedEnterHarness.VisibleCell(grid,b,col);
            var renderedA=VisibleText(ac).ToArray();var renderedB=VisibleText(bc).ToArray();
            TextBlock tile=tab switch{"Estimate"=>(TextBlock)page.FindName("TotalText"),"Materials"=>Mat().MatTileRevValue,_=>Sum().SummaryTileSellValue};
            // The real KP toolbar supports expanded cards OR the collapsed
            // one-line totals. A hidden TextBlock is not a visible amount.
            // Check the exact canonical total label in the user's active view;
            // the production waiting caption (or ':') must still fail.
            var compact=tab=="Estimate"?page.FindName("TotalsSummary") as TextBlock:null;
            bool gridVisible=grid.IsVisible,rowA=MoneyText(av,expectedA),rowB=MoneyText(bv,2.67m);
            bool renderA=renderedA.Any(t=>MoneyText(t,expectedA)),renderB=renderedB.Any(t=>MoneyText(t,2.67m));
            bool tileVisible=tile.IsVisible,tileValue=MoneyText(tile.Text,5.35m);
            bool compactVisible=compact?.IsVisible==true &&
                page.FindName("TotalsCards") is UIElement {Visibility:Visibility.Collapsed};
            bool compactValue=compact?.Text.Contains("ИТОГО с НДС "+Money.Format(5.35m)+" ₽",StringComparison.Ordinal)==true ||
                compact?.Text.Contains("ИТОГО с НДС "+5.35m.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"))+" ₽",StringComparison.Ordinal)==true;
            bool canonicalVisible=tileVisible?tileValue:compactVisible&&compactValue;
            bool summaryMaterial=tab!="Summary"||MoneyText(Sum().SummaryTileMatValue.Text,5.35m);
            bool opening=FirstOpening(tab,a,b,high);
            bool exact=gridVisible&&rowA&&rowB&&renderA&&renderB&&canonicalVisible&&summaryMaterial&&opening;
            Console.WriteLine($"RAW_SALE_FRAME tab={tab} phase={phase} high={high} row_A='{av}' row_B='{bv}' rendered_A='{string.Join("|",renderedA)}' rendered_B='{string.Join("|",renderedB)}' contract='{tile.Text}' compact='{compact?.Text}' grid_visible={gridVisible} row_A_exact={rowA} row_B_exact={rowB} render_A_exact={renderA} render_B_exact={renderB} tile_visible={tileVisible} tile_value={tileValue} compact_visible={compactVisible} compact_value={compactValue} summary_material={summaryMaterial} canonical_visible={canonicalVisible} normal_opening={opening} exact={exact}");
            return exact;
        }
        var visits=new HashSet<string>(StringComparer.Ordinal){"Estimate"};
        object? Image(string tab)=>State(tab=="Estimate"?"_estimate":tab=="Materials"?"_materialsData":"_costSummaryData");
        string CursorField(string tab)=>tab=="Estimate"?"_scopedCursor":tab=="Materials"?"_scopedMaterialsCursor":"_scopedSummaryCursor";
        void Show(string tab)
        {
            var before=Image(tab);bool first=visits.Add(tab);
            ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
            var mode=tab.ToLowerInvariant();
            Program.PumpUntil(()=>Unsafe()||Idle()&&Equals(State("_visibleEstimateMode"),mode)&&Image(tab) is not null,"raw sale "+tab+" owner");
            Need(!Unsafe()&&Idle(),"unsafe tab return "+tab);
            var actual=State(CursorField(tab)) as SqlWriteFeedCursor;
            Need(State("_scopedCursor") is SqlWriteFeedCursor owner && actual is not null &&
                owner.ProtocolEpoch==Epoch && owner.IsSameCompletedCheckpoint(actual),"tab not on same completed owner/checkpoint "+tab);
            Need(tab=="Estimate" || Equals(State(tab=="Materials"?"_materialsMode":"_summaryMode"),"kp"),
                "ordinary physical position mode required; no private mode override");
            var grid=Grid(tab);page.UpdateLayout();grid.ScrollIntoView(Row(tab,A),AmountColumn(tab));grid.UpdateLayout();
            // The first presented view may have been legitimately prewarmed
            // by the native opener. Distinguish that from a true cold packet.
            Console.WriteLine($"RAW_SALE_VISIT tab={tab} first={first} cold_source={before is null} retained_source={ReferenceEquals(before,Image(tab))} cursor={actual!.Version}");
        }
        bool AllFrames(bool high,string phase)
        {
            bool result=true;
            foreach(var tab in Tabs){Show(tab);result&=Frame(tab,high,phase);}
            return result;
        }
        bool Enter(string tab)
        {
            var grid=Grid(tab);var col=PriceColumn(tab);var row=Row(tab,A);
            grid.ScrollIntoView(row,col);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col);
            Need(cell is not null,"actual price cell not in viewport "+tab);
            GridEditingChecks.Click(cell!,1);
            Need(!cell!.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null,"single click must only select");
            var typed=GridEditingChecks.TypeAtCell(cell,Input[..1]);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            Need(typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==Input[..1]&&
                ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col),"routed first symbol refused "+tab);
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,Input[1..]));
            Need(NumberText.Parse(editor!.Text)==decimal.Parse(Input,CultureInfo.InvariantCulture),"editor lost actual raw input "+tab);
            int commits=0;bool canceled=false;
            void Observe(object? _,DataGridCellEditEndingEventArgs e)
            {
                if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col)&&e.EditAction==DataGridEditAction.Commit)
                {commits++;canceled|=e.Cancel;}
            }
            grid.CellEditEnding+=Observe;
            try{ScopedEnterHarness.Enter(grid);}
            finally{grid.CellEditEnding-=Observe;}
            Console.WriteLine($"RAW_SALE_ENTER tab={tab} actual_commit_events={commits} canceled={canceled}");
            return commits==1&&!canceled;
        }
        bool Pending(int count,out Guid operation)
        {
            operation=Guid.Empty;
            if(Unsafe()||History("_scopedUndo").Length!=count ||
                State("_scopedQueue") is not ContractCellSaveQueue {PendingCount:>0,Blocked:false} ||
                Member(State("_scopedCellBurst"),"Accepted") is not IEnumerable list)return false;
            var entries=list.Cast<object>().ToArray();
            if(entries.Length!=1||Member(entries[0],"Completion") is not Task {IsCompleted:false} ||
                Member(entries[0],"Command") is not SqlWritePreparedCommand cmd || cmd.Intent.ClientSessionId!=session)return false;
            operation=cmd.Intent.OperationId;
            return cmd.Intent.Changes.Any(c=>c.Target==Price&&Same(c.Expected.Value,Lower)&&Same(c.Desired.Value,Higher));
        }
        bool Own((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) item)=>
            SqlWriteReceipt.IsConfirmed(session,item.Command.Intent,item.Result)&&
            item.Command.Intent.ClientSessionId==session&&item.Result.Receipt is {} receipt&&
            receipt.Changes.Any(c=>c.Target==Price)&&receipt.Changes.All(c=>
                c.Target.Entity==SqlWriteEntity.Position&&c.Target.Id==A&&(c.Target==Price||c.Before.Equals(c.After)));
        bool Undo(string tab,int start,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) item)
        {
            Show(tab);
            Need(History("_scopedUndo").Length==start+1&&History("_scopedUndo")[^1].Command.Intent.OperationId==item.Command.Intent.OperationId&&
                Own(item)&&page.FindName("UndoButton") is Button {IsEnabled:true},"only confirmed own A can be undone");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==start,"actual own raw sale Undo");
            Need(!Unsafe()&&Idle()&&History("_scopedUndo").Length==start,"Undo refused/unresolved; no replay");
            var redo=History("_scopedRedo");
            bool receipt=redo.Length==1&&Own(redo[^1])&&redo[^1].Result.Receipt!.Changes.Any(c=>
                c.Target==Price&&Same(c.After.Value,Lower));
            bool exact=NativeExact(baseline,tab+"_undo");
            Console.WriteLine($"RAW_SALE_UNDO tab={tab} own_inverse_receipt={receipt} native_baseline={exact}");
            Need(exact,"own exact baseline not restored; stop");
            bool frames=AllFrames(false,tab+"_undo_return");
            return receipt&&frames;
        }

        bool passed=true;
        foreach(var tab in Tabs)
        {
            Show(tab);
            passed&=Frame(tab,false,tab+"_start");
            Need(NativeExact(baseline,tab+"_start")&&History("_scopedUndo").Length==0,"independent cycle not restored");
            int start=History("_scopedUndo").Length;Guid operation=Guid.Empty;bool held=false;
            string? heldError=null;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) "+
                    "JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx);
                hold.Parameters.AddWithValue("@id",A);hold.Parameters.AddWithValue("@doc",document);hold.CommandTimeout=5;
                Need(Convert.ToInt64(hold.ExecuteScalar())==A,"exact A lock refused");
                try
                {
                    bool entered=Enter(tab);
                    // One actual render turn after the routed Enter, not an
                    // artificial delay until the expected amount appears.
                    page.Dispatcher.Invoke(DispatcherPriority.Render,new Action(()=>{}));
                    bool pending=Pending(start,out operation);
                    bool frame=Frame(tab,true,tab+"_held_first_render");
                    held=entered&&pending&&frame;
                    Console.WriteLine($"RAW_SALE_HELD tab={tab} pending_exact_native={pending} own_unacked={History("_scopedUndo").Length==start} operation={operation} pass={held}");
                }
                catch(Exception ex)
                {
                    heldError=ex.Message;Console.WriteLine($"RAW_SALE_HELD_REFUSED tab={tab} {ex.Message}");
                    // An uncommitted editor must not be committed by the later
                    // cleanup navigation. Accepted native writes are not retried.
                    var grid=Grid(tab);
                    if(GridEditInteraction.EditingCellContent(grid) is not null||GridEditInteraction.HasPendingEdit(grid))
                    {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                }
                finally{tx.Rollback();}
            }
            Program.PumpUntil(()=>Unsafe()||Idle(),"raw sale actual ACK "+tab);
            Need(!Unsafe()&&Idle(),"unresolved/refused receipt; no re-execution");
            var history=History("_scopedUndo");
            if(history.Length==start)
            {
                Need(NativeExact(baseline,tab+"_not_applied"),"no own confirmed ticket but native state changed; stop");
                Console.WriteLine($"RAW_SALE_RESULT tab={tab} applied=false held={held} error={heldError}");
                passed=false;continue;
            }
            Need(history.Length==start+1&&Own(history[^1]),"unexpected/foreign confirmed receipt; no inverse");
            var own=history[^1];var change=own.Result.Receipt!.Changes.Single(c=>c.Target==Price);
            bool receipt=operation!=Guid.Empty&&own.Command.Intent.OperationId==operation&&
                Same(change.Before.Value,Lower)&&Same(change.After.Value,Higher);
            bool post=false,undo=false;
            try
            {
                // Check hidden and visible consumers after the real sparse ACK;
                // first visits to the cost views also exercise their cold packet.
                post=NativeExact(upper,tab+"_ack");
                post&=AllFrames(true,tab+"_ack_return");
            }
            finally{undo=Undo(tab,start,own);}
            bool cycle=held&&receipt&&post&&undo&&heldError is null;
            Console.WriteLine($"RAW_SALE_RESULT tab={tab} held={held} raw_receipt={receipt} terminal_frames={post} own_undo={undo} pass={cycle}");
            passed&=cycle;
        }
        bool restored=NativeExact(baseline,"terminal"),clean=Idle()&&!Unsafe();
        passed&=restored&&clean&&Tabs.All(tab=>normalOpening.GetValueOrDefault(tab));
        Console.WriteLine($"RAW_SALE_ALL_TABS pass={passed} native_baseline={restored} no_pending={clean}");
        return passed?0:1;
    }

    private static Dictionary<(long,string),object?> ReadNative(string connection,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        // Full guard on the exact new fixture, including the actual document
        // terms and one exact false-rule tag, not a document chosen by label.
        using var cmd=new SqlCommand("""
            SELECT t.rules
            FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
            JOIN dbo.tags t ON DATALENGTH(t.[key])=DATALENGTH(c.form) AND t.[key] COLLATE Latin1_General_100_BIN2=c.form COLLATE Latin1_General_100_BIN2
            CROSS JOIN dbo.gmc_write_protocol pm
            WHERE c.id=@doc AND o.id=@obj AND o.archived=0 AND o.name=N'S01 raw sale proof object' AND c.name=N'S01 raw sale proof KP'
              AND c.kind=N'kp' AND c.form COLLATE Latin1_General_100_BIN2=N'kp' AND DATALENGTH(c.form)=DATALENGTH(N'kp')
              AND c.locked=0 AND c.company_id IS NULL AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
              AND c.stage_of IS NULL AND c.stage_rest=0 AND c.stage_sum IS NULL AND (c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0)
              AND c.smr_mode=N'sum' AND c.vat_rate=0 AND c.discount_percent=0 AND c.smr_amount=0 AND c.smr_percent=0
              AND c.transport_amount=0 AND c.pnr_amount=0 AND ISNULL(c.m2_mode,N'')=N''
              AND pm.id=1 AND pm.protocol_version=2 AND pm.epoch=@epoch
              AND (SELECT COUNT(*) FROM dbo.systems s WHERE s.contract_id=c.id)=1
              AND EXISTS(SELECT 1 FROM dbo.systems s WHERE s.contract_id=c.id AND s.id=@sys AND s.parent_id IS NULL AND s.stage_sys_src IS NULL)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links l WHERE l.document_id=c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id JOIN dbo.act_lines al ON al.position_id=p.id WHERE s.contract_id=c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.procurement pr ON pr.position_id=p.id WHERE p.system_id=@sys)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.positions child ON child.parent_id=p.id OR child.stage_src=p.id WHERE p.system_id=@sys)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.movements m ON m.position_id=p.id WHERE p.system_id=@sys)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.shipment_lines sh ON sh.position_id=p.id WHERE p.system_id=@sys);
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@obj",Object);
        cmd.Parameters.AddWithValue("@sys",SystemId);cmd.Parameters.AddWithValue("@epoch",Epoch);cmd.CommandTimeout=10;
        var result=new Dictionary<(long,string),object?>();
        using(var rd=cmd.ExecuteReader())
        {
            Need(rd.Read()&&!rd.IsDBNull(0),"native exact standalone fixture owner");
            using var rules=JsonDocument.Parse(rd.GetString(0));var obj=rules.RootElement;
            Need(obj.ValueKind==JsonValueKind.Object&&(Absent?obj.EnumerateObject().Count()==0:obj.EnumerateObject().Count()==1&&obj.TryGetProperty("round_rows",out var rule)&&rule.ValueKind==JsonValueKind.False),
                "exact explicit false or reviewed empty rules object only");
            Need(!rd.Read()&&rd.NextResult(),"unique literal kp tag required");
            var ids=new List<long>();
            while(rd.Read())
            {
                long id=Convert.ToInt64(rd["id"]);ids.Add(id);
                for(int i=0;i<rd.FieldCount;i++)result.Add((id,rd.GetName(i)),rd.IsDBNull(i)?null:rd.GetValue(i));
            }
            Need(ids.SequenceEqual([A,B])&&!rd.NextResult(),"exact two physical rows only");
        }
        foreach(var id in new[]{A,B})
        {
            object? V(string field)=>result[(id,field)];
            Need(Convert.ToInt64(V("system_id"))==SystemId&&Equals(V("name"),id==A?"S01 raw sale A":"S01 raw sale B")&&
                Same(V("qty"),1d)&&Same(V("purchase_price"),0d)&&Same(V("work_price"),0d)&&
                V("parent_id") is null&&V("stage_src") is null&&V("area_manual") is null&&
                Equals(V("out_of_kp"),false)&&(V("extra_json") is null or "" or "{}")&&
                (V("formulas") is null or "" or "{}")&&V("price") is double,"plain physical native row "+id);
        }
        tx.Commit();return result;
    }
}
