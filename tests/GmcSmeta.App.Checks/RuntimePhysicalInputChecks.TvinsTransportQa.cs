using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Four aliases of the same visible transport article on one fresh reviewed Twin.
// This is an actual WPF edit, not a synthetic extra or a direct SQL writer.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string TwinTransportFlag="GMC_INPUT_TWIN_SUMMARY_TRANSPORT";
    private static bool TransportFollowup => Environment.GetEnvironmentVariable(TwinTransportFlag)=="2";
    private static string TransportDatabase=>TransportFollowup?"GmcSmetaPilot_TxMeasure_20261228Transport2":"GmcSmetaPilot_TxMeasure_20261228Transport1";
    private static string TransportDeployment=>TransportFollowup?"416d3da35a83408aa066dca62c82c108":"17b926a38dc543fe89b6b7a06a2d6980";
    private static Guid TransportGuid=>new(TransportFollowup?"1cb7d5d8-5fdf-47e4-8780-f1970dc8f416":"61e8d26e-8ed6-4eda-85d8-da80871fd54f");
    private static Guid TransportEpoch=>new(TransportFollowup?"a492471d-55bc-49a9-a95d-014bfba4f859":"922ec780-07a8-4fcd-924a-ebf107798f75");
    private const int TransportDocument=20066;
    private static string TransportMarker=>Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-Summary-Transport-"+TransportGuid.ToString("N")+".once");
    internal static bool TwinTransportRequested=>Environment.GetEnvironmentVariable(TwinTransportFlag) is "1" or "2";
    internal static void RequireTwinTransportTarget(SqlConnectionStringBuilder target,Guid guid,string deployment,Guid epoch,int document)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",TwinTransportFlag};
        if(!TwinTransportRequested||Env("GMC_INPUT_DISPOSABLE_COPY")!="YES"||Env("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1"||
            target.InitialCatalog!=TransportDatabase||target.DataSource!="localhost"||!target.IntegratedSecurity||target.TrustServerCertificate||
            guid!=TransportGuid||deployment!=TransportDeployment||epoch!=TransportEpoch||epoch==Guid.Empty||document!=TransportDocument||File.Exists(TransportMarker)||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&!string.IsNullOrEmpty(Env(k))))
            throw new InvalidOperationException("TWIN_SUMMARY_TRANSPORT refused: exact fresh isolated Transport1 target required; never replay.");
    }

    internal static int RunTwinTransport(EstimateView page,string cs,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        RequireTwinTransportTarget(new SqlConnectionStringBuilder(cs),Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),document);
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TWIN_SUMMARY_TRANSPORT "+why+" no_replay=true");}
        Need(SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned runtime admission missing");
        _=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,TransportDatabase,TransportGuid,TransportEpoch,document:TransportDocument,objectId:10016,positions:1248);
        var cost=SqlTotalsArticle.TransportCost;var sell=SqlTotalsArticle.TransportAmount;
        var fields=new HashSet<string>(StringComparer.Ordinal){SqlTotalsArticlePolicy.Column(cost),SqlTotalsArticlePolicy.Column(sell),"transport_note"};
        var before=RuntimeTwinTotalsInputChecks.Read(cs,nonce,fields,includeTransportNote:true);
        Need(before.Journal==0&&before.Original.TransportNote is not null&&before.Cursor.ProtocolEpoch==TransportEpoch,"fresh transport native values missing");
        before.Original.RequireEditable([cost,sell]);
        object? S(string key)=>Member(page,key);
        bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
            Equals(S("_visibleEstimateMode"),"summary")&&S("_scopedCursor") is SqlWriteFeedCursor floor&&
            S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&summary.IsCompletedContinuationOf(floor)&&S("_scopedSummaryArticles") is SqlTotalsArticleOriginal;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        string Status()=> $"failed={Failed()} ready={Ready()} pending={S("_scopedWritePending")} awaiting={S("_saveAwaitingReadback")} undo={History().Length}";
        void Wait(string phase,Func<bool> current){Program.PumpUntil(()=>Failed()||current(),phase);Need(!Failed()&&current(),phase+" "+Status());}
        var session=(Guid)S("_scopedSession")!;
        Need(session!=Guid.Empty&&!Failed()&&History().Length==0&&History(false).Length==0,"fresh mounted history expected");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;Wait("open current actual Summary",Ready);
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;var grid=(DataGrid)panel.FindName("SummaryGrid");
        var initial=(CostSummaryData)S("_costSummaryData")!;
        var displayed=(SqlTotalsArticleOriginal)S("_scopedSummaryArticles")!;
        decimal Amount(SqlWriteValue v)=>v.Value is double d?Money.FromDouble(d):0m;
        var original=before.Original;
        Need(Equals(S("_summaryMode"),"kp")&&S("ScopedSummaryUnfiltered") is true&&
            initial.Extra.Where(e=>e.Kind=="trans").ToArray() is [var transport]&&transport.Cost==Amount(original.Value(cost))&&transport.Sell==Amount(original.Value(sell))&&
            S("_scopedCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(before.Cursor)&&
            displayed.Value(cost).Equals(original.Value(cost))&&displayed.Value(sell).Equals(original.Value(sell))&&Equals(displayed.TransportNote,original.TransportNote),
            "exact unfiltered mounted article owner differs");
        EstimateView.SummaryRow Row()=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.Kind=="extra"&&r.IsTransport);
        string Tile(string n)=>((TextBlock)panel.FindName(n)).Text;
        string Sum(decimal n)=>Math.Abs(n)>=.005m?Money.Format(n):"";
        bool Frame(CostSummaryData data,bool terminal)
        {
            var extra=data.Extra.Single(e=>e.Kind=="trans");var amounts=CostSummaryAmounts.Calculate(data);var row=Row();
            var total=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.Kind=="total");
            var current=(CostSummaryData)S("_costSummaryData")!;
            bool cells=row.PreviewTotalCostText==Sum(extra.Cost)&&row.PreviewTotalSellText==Sum(extra.Sell)&&
                row.ShownMoney.Value.MCostText==""&&row.ShownMoney.Value.MSellText=="";
            bool totals=total.ShownMoney.Value.TotalCostText==Sum(amounts.TotalCost)&&total.ShownMoney.Value.TotalSellText==Sum(amounts.PositionSell)&&
                total.ShownMoney.Value.MCostText==Sum(amounts.MaterialCost)&&total.ShownMoney.Value.MSellText==Sum(amounts.MaterialSell)&&
                total.ShownMoney.Value.WCostText==Sum(amounts.WorkCost)&&total.ShownMoney.Value.WSellText==Sum(amounts.WorkSell);
            bool tiles=Tile("SummaryTileMatValue")==Money.Format(amounts.DocumentMaterialSell)&&Tile("SummaryTileWorkValue")==Money.Format(amounts.WorkSell)&&
                Tile("SummaryTileCostValue")==Money.Format(amounts.TotalCost)&&Tile("SummaryTileSellValue")==Money.Format(amounts.DocumentSell)&&
                Tile("SummaryTileMatMarginValue")==Money.Format(amounts.MaterialMargin)&&Tile("SummaryTileWorkMarginValue")==Money.Format(amounts.WorkMargin);
            bool backing=!terminal||(current.Extra.SequenceEqual(data.Extra)&&CostSummaryAmounts.Calculate(current)==amounts&&row.TotalCostText==Sum(extra.Cost)&&row.TotalSellText==Sum(extra.Sell));
            Console.WriteLine($"TWIN_TRANSPORT_FRAME terminal={terminal} cost={extra.Cost} sell={extra.Sell} alias_cells_exact={cells} totals_exact={totals} tiles_exact={tiles} backing_exact={backing} {Status()}");
            return cells&&totals&&tiles&&backing;
        }
        var values=new Dictionary<SqlWriteTarget,SqlWriteValue>{{original.Target(cost),original.Value(cost)},{original.Target(sell),original.Value(sell)},
            {original.TransportNoteTarget,original.TransportNote!}};
        var ops=new HashSet<Guid>();
        void NativeImage(long journal)
        {
            var now=RuntimeTwinTotalsInputChecks.Read(cs,nonce,fields,includeTransportNote:true);
            Need(now.Journal==journal&&now.Collateral==before.Collateral&&now.Original.Target(cost)==original.Target(cost)&&
                now.Original.Value(cost).Equals(values[original.Target(cost)])&&now.Original.Value(sell).Equals(values[original.Target(sell)])&&
                Equals(now.Original.TransportNote,values[original.TransportNoteTarget])&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(now.Cursor),"native transport, note, collateral or cursor differs");
            Console.WriteLine($"TWIN_TRANSPORT_NATIVE journal={journal} all1248_positions_and_procurement_exact=true cost={now.Original.Value(cost).Value} sell={now.Original.Value(sell).Value} note_exact=true");
        }
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> next)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            Need(cmd.Adapter is SqlTotalsArticleCommand&&cmd.Intent.Changes.Count==next.Count&&ops.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes.All(ch=>values.TryGetValue(ch.Target,out var old)&&next.TryGetValue(ch.Target,out var desired)&&ch.Expected.Equals(old)&&ch.Desired.Equals(desired))&&
                SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is not null&&
                receipt.Changes.SequenceEqual(cmd.Intent.Changes.Select(ch=>new SqlWriteAppliedChange(ch.Target,ch.Expected,ch.Desired))),"exact owned transport receipt differs");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,cmd.Intent,step.Result);
            foreach(var pair in next)values[pair.Key]=pair.Value;
        }
        var states=new List<(CostSummaryData Data,Dictionary<SqlWriteTarget,SqlWriteValue> Values)>{(initial,new(values))};
        Need(Frame(initial,true),"initial real transport projection differs");
        using(var marker=new FileStream(TransportMarker,FileMode.CreateNew,FileAccess.Write))System.Text.Json.JsonSerializer.Serialize(marker,new{TransportDatabase,TransportGuid,TransportDeployment,TransportEpoch,TransportDocument,StartedUtc=DateTime.UtcNow});
        bool forwardExact=true,allImmediate=true;int confirmed=0;
        var planned=new[]{("m_msell",sell,1111m),("m_mcost",cost,2222m),("t_sell",sell,3333m),("t_cost",cost,4444m)};
        foreach(var (key,article,requested) in planned)
        {
            var target=original.Target(article);var amount=Amount(values[target])==requested?requested+1m:requested;
            var input=amount.ToString(CultureInfo.InvariantCulture);
            var next=new Dictionary<SqlWriteTarget,SqlWriteValue>{{target,SqlWriteValue.From((double)amount)}};
            if(article==cost)next.Add(original.TransportNoteTarget,SqlWriteValue.From(""));
            var expected=SqlServerCostSummary.PreviewCell(states[^1].Data,[],key,input);
            var row=Row();var column=grid.Columns.Single(c=>c.SortMemberPath==key);
            Window.GetWindow(page)!.Activate();grid.ScrollIntoView(row,column);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,column)??throw new InvalidOperationException("TWIN_SUMMARY_TRANSPORT alias cell not realized "+key);
            Need(column.Visibility==Visibility.Visible&&!column.IsReadOnly,"transport alias unavailable "+key);
            GridEditingChecks.Click(cell,1);
            Need(ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column)&&cell.IsKeyboardFocusWithin&&!cell.IsEditing,"physical alias click refused "+key);
            DataGridBeginningEditEventArgs? begun=null;
            void Capture(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column))begun=e;}
            grid.BeginningEdit+=Capture;var firstClock=Stopwatch.StartNew();TextCompositionEventArgs first;
            try{first=GridEditingChecks.TypeAtCell(cell,input[..1]);}finally{grid.BeginningEdit-=Capture;firstClock.Stop();}
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            bool admitted=first.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input[..1]&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column);
            Console.WriteLine($"TWIN_TRANSPORT_EDITOR alias={key} admitted={admitted} first_ms={firstClock.Elapsed.TotalMilliseconds:F2} beginning_seen={begun is not null} canceled={begun?.Cancel} {Status()}");
            if(!admitted)
            {
                grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
                Wait("actual alias refused, no replay",Ready);NativeImage(confirmed);Need(History().Length==confirmed&&History(false).Length==0,"refused alias altered history");
                forwardExact=false;break;
            }
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));Need(editor!.Text==input,"actual alias input differs "+key);
            var elapsed=Stopwatch.StartNew();ScopedEnterHarness.Enter(grid);elapsed.Stop();
            bool immediate=Frame(expected,false);allImmediate&=immediate;
            Console.WriteLine($"TWIN_TRANSPORT_ENTER alias={key} enter_ms={elapsed.Elapsed.TotalMilliseconds:F2} immediate={immediate} pending={page.HasUnsettledCacheWrites}");
            Wait("confirmed actual transport alias "+key,()=>Ready()&&History().Length==confirmed+1&&History(false).Length==0);
            Receipt(History()[^1],next);confirmed++;states.Add((expected,new(values)));NativeImage(confirmed);
            forwardExact&=Frame(expected,true);
        }
        int journal=confirmed;bool restored=true;
        // Every inverse is only for the already confirmed own top-of-stack
        // operation. A failed/uncertain writer exits above without replay.
        for(int i=confirmed-1;i>=0;i--)
        {
            var article=planned[i].Item2;var keys=new[]{original.Target(article)}.Concat(article==cost?new[]{original.TransportNoteTarget}:Array.Empty<SqlWriteTarget>());
            var inverse=keys.ToDictionary(key=>key,key=>states[i].Values[key]);
            CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
            Wait("actual own transport Undo",()=>Ready()&&History().Length==i&&History(false).Length==confirmed-i);
            Receipt(History(false)[^1],inverse);journal++;NativeImage(journal);restored&=Frame(states[i].Data,true);
        }
        bool nativeRestored=values.All(p=>states[0].Values[p.Key].Equals(p.Value));
        Console.WriteLine($"TWIN_TRANSPORT_TERMINAL confirmed_aliases={confirmed}/4 own_receipts={ops.Count} forward_exact={forwardExact} restored_exact={restored} immediate={allImmediate} native_restore={nativeRestored} no_replay=true");
        return confirmed==4&&forwardExact&&restored&&nativeRestored&&ops.Count==8&&(!TransportFollowup||allImmediate)?0:1;
    }
}