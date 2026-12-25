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

// Header A can lend provisional figures to Summary while its actual SQL is
// held. B is deliberately NOT admitted to the current sale/qty-only mixed
// lane. After A's real ACK the independent work rate has its ordinary route.
internal static class RuntimePercentHeaderSummaryWorkChecks
{
    private static bool SumMode=>Environment.GetEnvironmentVariable("GMC_INPUT_SUM_HEADER_SUMMARY_WORK")=="1";
    private static bool PercentMode=>Environment.GetEnvironmentVariable("GMC_INPUT_PERCENT_HEADER_SUMMARY_WORK")=="1";
    internal static bool Enabled=>SumMode||PercentMode;
    private static string Database=>SumMode?"GmcSmetaPilot_Test_Dot_WorkSummarySumHeader_20261226":"GmcSmetaPilot_Test_Dot_WorkSummaryPercentHeaderD_20261226";
    private static string Deployment=>SumMode?"c5e13e0c9fc94ef7872f5fb86c35ecaf":"85820ccb32ca42d9b6a3774e11962055";
    private static Guid Id=>Guid.Parse(SumMode?"8b852106-4820-47f8-8e4e-3f6f4839fb93":"a5a950aa-d58b-485a-9b44-1bcede32f480");
    private static Guid Epoch=>Guid.Parse(SumMode?"52a25a64-90bc-4273-919a-091b8f6be579":"7e23c356-ece5-499c-9cec-b1d24f3bad51");
    private const int Document=30072,Position=71132;
    private static decimal OldHeader=>SumMode?138.2m:7.5m;
    private static decimal NewHeader=>SumMode?177.25m:11.25m;
    private static long OtherHeaderBits=>SumMode?0L:0x4061466666666666L;
    private const decimal OldWork=312312m,NewWork=312313.25m;
    private static string Mode=>SumMode?"sum":"percent";
    private static string Marker=>SumMode?"SUM_HEADER":"PERCENT_HEADER";
    private static SqlTotalsArticle HeaderArticle=>SumMode?SqlTotalsArticle.SmrAmount:SqlTotalsArticle.SmrPercent;
    private static string HeaderField=>SqlTotalsArticlePolicy.Column(HeaderArticle);
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static SqlWriteTarget HeaderTarget=>new(SqlWriteEntity.Contract,Document,HeaderField);
    private static readonly SqlWriteTarget WorkTarget=new(SqlWriteEntity.Position,Position,"work_sell");
    private static object? Get(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException(Marker+"_SUMMARY_WORK: "+why);}
    private static SqlWriteValue V(decimal amount)=>SqlWriteValue.From((double)amount);
    private sealed record NativeImage(SqlWriteFeedCursor Cursor,EstimateDocument Parent,CostSummaryData Summary,
        SqlWriteValue Header,SqlWriteValue Work,string Collateral,long Journal);

    private static NativeImage Read(string connection,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"native generation changed");
        var parent=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        var summary=SqlServerCostSummary.Summary(conn,Document,out _,out _,transaction:tx,rehearsalSchema:32,includeProcurementIdentity:true,openingSummary:true);
        using var cmd=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.company_id IS NULL AND c.locked=0
                AND c.smr_mode=@mode AND c.stage_of IS NULL AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
            SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;
            SELECT CASE WHEN @sum=1 THEN c.smr_amount ELSE c.smr_percent END,p.work_sell,p.qty,p.work_cost,p.work_price,CASE WHEN @sum=1 THEN c.smr_percent ELSE c.smr_amount END,
                (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)
            FROM dbo.contracts c JOIN dbo.systems s ON s.contract_id=c.id JOIN dbo.positions p ON p.system_id=s.id
            WHERE c.id=@doc AND p.id=@position AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                AND NOT EXISTS(SELECT 1 FROM dbo.procurement q WHERE q.position_id=p.id);
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@position",Position);cmd.Parameters.AddWithValue("@mode",Mode);cmd.Parameters.AddWithValue("@sum",SumMode);using var r=cmd.ExecuteReader();
        var collateral=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            for(int set=0;set<3;set++)
            {
                writer.Write(r.FieldCount);int count=0;
                while(r.Read())
                {
                    writer.Write(true);count++;long id=SqlInteger.ReadInt64(r,r.GetOrdinal("id"));
                    for(int i=0;i<r.FieldCount;i++)
                    {
                        string name=r.GetName(i);writer.Write(name);
                        if(!(set==0&&name==HeaderField||set==2&&id==Position&&name=="work_sell"))SqlNativeValueWitness.WriteEvidence(writer,r,i);
                    }
                }
                writer.Write(false);Need(count==(set==0?1:set==1?20:47)&&r.NextResult(),"exact owner/system/position count changed");
            }
        });
        Need(r.Read()&&r.GetDouble(2)==8.6d&&r.GetDouble(3)==321d&&r.IsDBNull(4)&&
            BitConverter.DoubleToInt64Bits(r.GetDouble(5))==OtherHeaderBits,"exact independent work and stored SMR operands changed");
        var headerValue=SqlWriteValue.From(r.GetDouble(0));var work=SqlWriteValue.From(r.GetDouble(1));long journal=r.GetInt64(6);
        Need(!r.Read()&&!r.NextResult(),"ambiguous native snapshot");r.Close();tx.Commit();return new(cursor,parent,summary,headerValue,work,collateral,journal);
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        Need(Enabled&&SumMode!=PercentMode&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST")=="1"&&new SqlConnectionStringBuilder(connection).InitialCatalog==Database&&
            document==Document&&Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==Id&&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only exact untouched header fixture");
        object? S(string name)=>Get(page,name);
        T Control<T>(string name) where T:class=>(T)page.FindName(name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        var before=Read(connection,nonce);var session=(Guid)S("_scopedSession")!;
        Need(Idle()&&!Unsafe()&&History().Length==0&&History(false).Length==0&&before.Journal==0&&before.Header.Equals(V(OldHeader))&&before.Work.Equals(V(OldWork))&&
            before.Parent.SmrMode==Mode&&before.Parent.SmrPercent==(SumMode?0m:OldHeader)&&before.Summary.DocumentTotals==before.Parent.Totals&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Cursor),"fresh exact native header owner required");
        ContractTotals ExpectedParent(bool changed)=>changed?Totals.WithClientArticles(before.Parent.Totals with {
            Smr=SumMode?NewHeader:Totals.PercentSmr(before.Parent.Totals.Materials,NewHeader)},before.Parent.VatTop,before.Parent.Totals.Transport,before.Parent.Totals.Pnr):before.Parent.Totals;
        var changedParent=ExpectedParent(true);Need(changedParent.Smr!=before.Parent.Totals.Smr,"header edit must change canonical contract SMR");
        void OpenSummary()
        {
            Control<RadioButton>("SummaryModeTab").IsChecked=true;
            Program.PumpUntil(()=>Unsafe()||Idle()&&Equals(S("_visibleEstimateMode"),"summary")&&S("_costSummaryData") is CostSummaryData,"exact Summary publication");
            Need(!Unsafe()&&Equals(S("_summaryMode"),"kp")&&S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&
                S("_scopedCursor") is SqlWriteFeedCursor owner&&summary.IsSameCompletedCheckpoint(owner),"current Summary missing");
        }
        OpenSummary();var panel=(FrameworkElement)Control<Border>("SummaryPanel").Child;
        var sg=(DataGrid)panel.FindName("SummaryGrid");var workColumn=sg.Columns.Single(c=>c.SortMemberPath=="w_usell"&&c.Visibility==Visibility.Visible);
        EstimateView.SummaryRow Row()=>sg.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow&&r.PositionId==Position);
        string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
        string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>[Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
        string[] Paint(EstimateView.SummaryRow row)=>[row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,row.ShownMoney.Value.WCostText,
            row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];
        bool ExactSummary(CostSummaryData data)
        {
            if(!Equals(S("_visibleEstimateMode"),"summary")||!panel.IsVisible)return false;
            var amounts=CostSummaryAmounts.Calculate(data);var native=data.Rows.Single(r=>r.Id==Position);
            var rows=sg.Items.OfType<EstimateView.SummaryRow>().ToArray();var row=rows.SingleOrDefault(r=>r.IsPositionRow&&r.PositionId==Position);
            var total=rows.SingleOrDefault(r=>r.IsTotalRow);var group=rows.SingleOrDefault(r=>r.IsSystemHeader&&r.SystemId==native.SystemId);
            if(row is null||total is null||group is null)return false;
            var members=data.Rows.Where(r=>group.MemberIds.Contains(r.Id)).ToArray();
            if(row.PreviewWorkCostText!=SummaryMoneyDisplay.Unit(native.UWcost,false,false).Text||row.PreviewWorkSellText!=SummaryMoneyDisplay.Unit(native.UWsell,false,false).Text||
                !Paint(row).SequenceEqual(Values(native.MCost,native.MSell,native.WCost,native.WSell))||
                !Paint(group).SequenceEqual(Values(members.Sum(r=>r.MCost),members.Sum(r=>r.MSell),members.Sum(r=>r.WCost),members.Sum(r=>r.WSell)))||
                !Paint(total).SequenceEqual(Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell)))return false;
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),
                ("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            return tiles.All(p=>panel.FindName(p.Item1) is TextBlock value&&value.IsVisible&&value.Text==Money.Format(p.Item2))&&
                panel.FindName("SummaryTileWorkDetail") is TextBlock detail&&detail.Text.Contains("СМР по смете: "+Money.Format(data.SmrContract),StringComparison.Ordinal);
        }
        Need(ExactSummary(before.Summary),"baseline Summary row/group and six tile figures differ");
        void OpenEstimate()
        {
            Control<RadioButton>("EstimateModeTab").IsChecked=true;
            Program.PumpUntil(()=>Unsafe()||Idle()&&Equals(S("_visibleEstimateMode"),"estimate"),"native KP publication");
            Need(!Unsafe()&&Equals(S("_visibleEstimateMode"),"estimate"),"KP not current");
        }
        OpenEstimate();var header=Control<TextBox>("SmrEdit");var eg=Control<DataGrid>("EstimateGrid");
        Window.GetWindow(page)!.Activate();page.UpdateLayout();
        Need(header.IsVisible&&!header.IsReadOnly&&header.IsEnabled&&NumberText.Parse(header.Text)==OldHeader,
            $"real SMR header editor unavailable: visible={header.IsVisible} read_only={header.IsReadOnly} enabled={header.IsEnabled} text={header.Text} footer={Control<DockPanel>("TotalsFooterPanel").Visibility} cards={Control<ScrollViewer>("TotalsCardsViewport").Visibility} article={S("_scopedArticleOriginal") is not null}");
        // Observe the actual fast-path inputs before the native gesture. These
        // are read-only owner checks and pure projection, not a second write.
        int AcceptedCount()=>((System.Collections.ICollection?)Get(S("_scopedCellBurst"),"Accepted"))?.Count??0;
        object? Call(string name,params object?[] args)=>typeof(EstimateView).GetMethod(name,Members)!.Invoke(page,args);
        void ProbeAdmission()
        {
            var doc=(EstimateDocument)S("_estimate")!;
            var original=S("_scopedArticleOriginal") as SqlTotalsArticleOriginal;
            var capture=Call("CaptureHeaderTotalsInput",header,HeaderField);
            var current=Get(capture,"Current") as Func<bool>;
            // Regression: a real provider-owned native mode is not the CLR's
            // interned literal, but has the same exact ordinal value and must
            // enter the already-protected header route (not the fallback).
            Need(original?.SmrMode.Value is string mode&&mode==Mode&&!ReferenceEquals(mode,Mode)&&
                capture is not null&&current?.Invoke()==true,"actual non-interned native mode did not enter the protected header path");
            if(SumMode)
                Need(S("_scopedModeOriginal") is SqlSmrModeOriginal { Identity.LegalOwner:not null,OrdinaryDirectArticle:{LegalOwner:null} direct } modeOwner&&
                    ReferenceEquals(direct,original)&&SqlTotalsArticlePolicy.Articles.All(a=>direct.Value(a).Equals(modeOwner.Identity.Value(a))),
                    "exact current mode Snapshot did not supply the ordinary native article image");
            bool ready=Call("ScopedEstimateReady",doc) is true;
            bool articleReady=Call("ScopedArticleAvailable",original,HeaderArticle) is true;
            bool projection=false, projectedTotal=false, articleImage=false, independent=false, intentCurrent=false;
            string? refusal=null;
            try
            {
                if(original is not null)
                {
                    var proposed=new SqlWriteChange(original.Target(HeaderArticle),original.Value(HeaderArticle),V(NewHeader));
                    var projected=SumMode?AcceptedMoneyImage.FromArticles(doc,original,[proposed])?.Document:original.ProjectPercentHeader(doc,[proposed]);
                    projection=projected is not null;projectedTotal=projected?.Totals==changedParent;
                    articleImage=projected is not null&&AcceptedMoneyImage.FromArticles(doc,original,[proposed],projected) is not null;
                    var command=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,
                        new Dictionary<SqlTotalsArticle,decimal?>{{HeaderArticle,NewHeader}});
                    independent=command.IsIndependentArticle(HeaderField);
                    var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                    intentCurrent=Call("ScopedQueueIntentCurrent",prepared,connection,nonce,Epoch) is true;
                }
            }
            catch(Exception ex){refusal=ex.GetBaseException().Message;}
            Console.WriteLine($"{Marker}_READINESS ordinary={S("OrdinaryEstimateMoneyOwner")} header={capture is not null} owner_current={current?.Invoke()} document_ready={ready} group_ready={S("PreparedGroupMoneyReady")} article_ready={articleReady} cells={S("_scopedCells") is not null} burst={S("_scopedCellBurst") is not null} raw_round={doc.RoundRows} tag_rule={doc.RowRounding} stats_equal={doc.Statistics==EstimateReader.Statistics(doc.Totals)} model_exact={doc.Totals==before.Parent.Totals} projection={projection} projected_total={projectedTotal} article_image={articleImage} independent={independent} intent_current={intentCurrent} refusal={refusal}");
        }
        ProbeAdmission();
        var pending=before.Summary with {DocumentTotals=changedParent,SmrContract=changedParent.Smr};
        bool pendingExact=false,blocked=false,footerExact=false,heldNative=false;long accepted=0;double navMs=0,paintMs=0,enterMs=0;
        using(var blocker=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var hold=blocker.BeginTransaction(IsolationLevel.Serializable))
        {
            try
            {
                using var lockRow=new SqlCommand("SELECT id FROM dbo.contracts WITH(UPDLOCK,HOLDLOCK) WHERE id=@doc AND company_id IS NULL AND smr_mode=@mode AND CASE WHEN @sum=1 THEN smr_amount ELSE smr_percent END=@old AND locked=0",blocker,hold){CommandTimeout=5};
                lockRow.Parameters.AddWithValue("@doc",Document);lockRow.Parameters.AddWithValue("@mode",Mode);lockRow.Parameters.AddWithValue("@sum",SumMode);lockRow.Parameters.AddWithValue("@old",(double)OldHeader);Need(Convert.ToInt64(lockRow.ExecuteScalar())==Document,"failed to hold exact typed header SQL");
                Need(header.Focus(),"actual header focus failed");header.SelectAll();TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,header,NewHeader.ToString(CultureInfo.InvariantCulture)));
                Need(NumberText.Parse(header.Text)==NewHeader,"actual header input differs");
                var source=PresentationSource.FromVisual(header)!;var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Enter){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                var timer=Stopwatch.StartNew();header.RaiseEvent(key);if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;header.RaiseEvent(key);}enterMs=timer.Elapsed.TotalMilliseconds;
                if(header.IsKeyboardFocusWithin)eg.Focus();
                int Count()=>AcceptedCount();
                // Before any navigation, record ownership and the actual
                // footer, not a reconstruction made after the tab switch.
                Console.WriteLine($"{Marker}_ENTERED accepted={Count()} burst={S("_scopedCellBurst") is not null} header_preview={S("CurrentHeaderPreview") is EstimateDocument} accepted_tab={S("NavigableCellTab") is not null} standalone_pending={S("_scopedWritePending")} order_pending={S("ScopedQueuePending")} pending_readback={S("_saveAwaitingReadback")} actual_total={Control<TextBlock>("TotalText").Text} expected_total={changedParent.Total}");
                string N2(decimal n)=>n.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
                footerExact=Control<TextBlock>("TotalText").Text==N2(changedParent.Total)&&Count()==1;
                timer.Restart();Control<RadioButton>("SummaryModeTab").IsChecked=true;navMs=timer.Elapsed.TotalMilliseconds;
                Program.PumpUntil(()=>Unsafe()||ExactSummary(pending)||timer.ElapsedMilliseconds>=3000,"held header passive Summary paint");
                paintMs=timer.Elapsed.TotalMilliseconds;pendingExact=ExactSummary(pending)&&Count()==1&&History().Length==0;
                if(pendingExact)
                {
                    var row=Row();var cell=ScopedEnterHarness.VisibleCell(sg,row,workColumn);
                    if(cell is null){sg.ScrollIntoView(row,workColumn);sg.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(sg,row,workColumn);}
                    var ready=typeof(EstimateView).GetMethod("SummaryBurstScalarReady",Members)!;
                    // Read-only actual admission result. Never type a command
                    // if the expected independent-field refusal is absent.
                    if(cell is not null&&ready.Invoke(page,[row,"w_usell",false]) is false)
                    {
                        GridEditingChecks.Click(cell,1);GridEditingChecks.TypeAtCell(cell,"9");
                        blocked=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(sg)) is null&&Count()==1;
                        if(!blocked){sg.CancelEdit(DataGridEditingUnit.Cell);sg.CancelEdit(DataGridEditingUnit.Row);}
                    }
                }
                using var ro=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var rt=ro.BeginTransaction(IsolationLevel.Snapshot);
                using var query=new SqlCommand("SELECT CASE WHEN @sum=1 THEN c.smr_amount ELSE c.smr_percent END,p.work_sell,(SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations) FROM dbo.contracts c JOIN dbo.systems s ON s.contract_id=c.id JOIN dbo.positions p ON p.system_id=s.id WHERE c.id=@doc AND p.id=@pos;",ro,rt);
                query.Parameters.AddWithValue("@doc",Document);query.Parameters.AddWithValue("@pos",Position);query.Parameters.AddWithValue("@sum",SumMode);using var r=query.ExecuteReader();
                heldNative=r.Read()&&r.GetDouble(0)==(double)OldHeader&&r.GetDouble(1)==(double)OldWork&&r.GetInt64(2)==0&&!r.Read();r.Close();rt.Commit();accepted=Count();
                Console.WriteLine($"{Marker}_HELD enter_ms={enterMs:F2} tab_ms={navMs:F2} painted_ms={paintMs:F2} footer_exact={footerExact} passive_summary_exact={pendingExact} work_editor_refused={blocked} accepted={accepted} journal0_native_held={heldNative}");
            }
            finally { if(hold.Connection is not null)hold.Rollback(); }
        }
        Program.PumpUntil(()=>Unsafe()||Idle()&&History().Length==1,"confirm actual SMR header");
        Need(!Unsafe()&&History().Length==1,"header confirmation missing; no replay");
        var opIds=new HashSet<Guid>();
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,SqlWriteTarget target,decimal old,decimal next)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            Need((target==HeaderTarget?cmd.Adapter is SqlTotalsArticleCommand:cmd.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true})&&
                opIds.Add(cmd.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt?.Changes is [var change]&&change.Target==target&&change.Before.Equals(V(old))&&change.After.Equals(V(next)),"wrong exact typed own receipt");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);using var r=sql.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"actual journal differs");
        }
        NativeImage VerifyNative(bool headerChanged,bool workChanged,int journal)
        {
            var native=Read(connection,nonce);var totals=ExpectedParent(headerChanged);
            Need(native.Journal==journal&&native.Collateral==before.Collateral&&native.Header.Equals(V(headerChanged?NewHeader:OldHeader))&&
                native.Work.Equals(V(workChanged?NewWork:OldWork))&&native.Parent.Totals==totals&&native.Summary.DocumentTotals==totals&&
                native.Summary.SmrContract==totals.Smr&&S("_scopedCursor") is SqlWriteFeedCursor current&&current.IsSameCompletedCheckpoint(native.Cursor),"native independent header/work/untouched fields or canonical terms changed");
            var work=native.Summary.Rows.Single(r=>r.Id==Position);
            Need(work.UWsell==(workChanged?NewWork:OldWork)&&work.WSell==Money.Amount(8.6m,workChanged?NewWork:OldWork,MidpointRounding.ToEven),"independent summary work amount differs");
            return native;
        }
        VerifyReceipt(History()[^1],HeaderTarget,OldHeader,NewHeader);var afterHeader=VerifyNative(true,false,1);OpenSummary();Need(ExactSummary(afterHeader.Summary),"authoritative header Summary figures differ");
        var workRow=Row();var workCell=ScopedEnterHarness.VisibleCell(sg,workRow,workColumn);
        if(workCell is null){sg.ScrollIntoView(workRow,workColumn);sg.UpdateLayout();workCell=ScopedEnterHarness.VisibleCell(sg,workRow,workColumn);}
        Need(workCell is not null,"actual work editor absent after header confirmation");
        GridEditingChecks.Click(workCell!,1);var typed=GridEditingChecks.TypeAtCell(workCell!,"3");var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(sg));
        Need(typed.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text=="3","standard independent work editor not admitted after A ACK");
        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,"12313.25"));Need(NumberText.Parse(editor!.Text)==NewWork,"actual work value differs");ScopedEnterHarness.Enter(sg);
        Program.PumpUntil(()=>Unsafe()||Idle()&&History().Length==2,"confirm independent Summary work after header ACK");
        Need(!Unsafe()&&History().Length==2,"work confirmation missing; no replay");VerifyReceipt(History()[^1],WorkTarget,OldWork,NewWork);
        Need(ExactSummary(VerifyNative(true,true,2).Summary),"actual work figures or header contract differ");
        void Undo(int count){var button=Control<Button>("UndoButton");Need(button.IsEnabled&&button.IsVisible,"own Undo unavailable");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Program.PumpUntil(()=>Unsafe()||Idle()&&History().Length==count,"confirm own Undo");Need(!Unsafe()&&History().Length==count,"Undo refused; no replay");}
        Undo(1);VerifyReceipt(History(false)[^1],WorkTarget,NewWork,OldWork);Need(ExactSummary(VerifyNative(true,false,3).Summary),"own independent work inverse differs");
        OpenEstimate();
        // Exact actual confirmed A in the current owner. The probe creates no
        // write, and the post-reservation predicate must NOT grant authority
        // while idle or for a different native desired value.
        var headerStep=History()[^1];var headerAdapter=(SqlTotalsArticleCommand)headerStep.Command.Adapter;
        var probe=headerAdapter.CreateInverse(session,headerStep.Result,Guid.NewGuid());
        var inverseProbe=SqlWriteExecutor.Prepare(probe.Intent,probe);
        var witness=Call("CaptureHeaderTotalsHistoryOwner",true,headerStep,inverseProbe);
        var idleProof=Get(witness,"Idle") as Func<bool>;var admissionProof=Get(witness,"BeforeAdmission") as Func<bool>;
        var currentOriginal=(SqlTotalsArticleOriginal)S("_scopedArticleOriginal")!;
        var wrong=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,currentOriginal,Guid.NewGuid(),session,
            new Dictionary<SqlTotalsArticle,decimal?>{{HeaderArticle,NewHeader+1m}});
        var wrongProbe=SqlWriteExecutor.Prepare(wrong.Intent,wrong);
        Need(witness is not null&&idleProof?.Invoke()==true&&admissionProof?.Invoke()==false&&
            Call("CaptureHeaderTotalsHistoryOwner",true,headerStep,wrongProbe) is null,"header history lost exact idle/admission or wrong-command authority");
        Console.WriteLine($"{Marker}_HISTORY_OWNER idle_exact=true pre_dispatch_refused=true wrong_inverse_refused=true");
        Undo(0);VerifyReceipt(History(false)[^1],HeaderTarget,NewHeader,OldHeader);VerifyNative(false,false,4);OpenSummary();Need(ExactSummary(before.Summary),"restored Summary differs");
        Need(opIds.Count==4&&footerExact&&pendingExact&&blocked&&heldNative&&accepted==1,"pending passive display/refusal evidence not complete (all confirmed own values restored)");
        Console.WriteLine($"{Marker}_SUMMARY_WORK_RESULT actual_held_header=true passive_summary_exact=true protected_work_before_ack_refused=true work_after_ack=true native_receipts=4 exact_native_restore=true separate_roles=true mixed_admission=false");
        return 0;
    }
}
