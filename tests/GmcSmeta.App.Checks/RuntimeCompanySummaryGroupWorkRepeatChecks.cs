using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native company TVINS B1 System work-sell repeat. The whole visible group
// has named procurement but no invoice fact; keep all collateral data exact.
// No setup DML, direct editor/writer calls, artificial receipts or retries.
internal static class RuntimeCompanySummaryGroupWorkRepeatChecks
{
    internal const string Flag="GMC_INPUT_COMPANY_SUMMARY_GROUP_WORK_REPEAT";
    private const string Manifest="GMC_INPUT_COMPANY_SUMMARY_GROUP_WORK_REPEAT_MANIFEST";
    private const string Database="GmcSmetaPilot_Test_Dot_CompanyWorkRepeat_20261229A";
    private const string UndoDatabase="GmcSmetaPilot_Test_Dot_CompanyWorkRepeatUndo_20261229A";
    private const string UndoSparseFlag="GMC_INPUT_COMPANY_SUMMARY_GROUP_WORK_UNDO_SPARSE";
    private static bool UndoSparseRequested=>Env(UndoSparseFlag)=="1";
    private const int Document=20066,Object=10016,Positions=1248,Systems=90,Roots=431;
    private const long SystemId=32559;
    private static readonly long[] Ids=[57173,57338,57545,57958,57967,58122,58123,81191];
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private static string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("COMPANY_SUMMARY_GROUP_REPEAT: "+why);}
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget Target(long id)=>new(SqlWriteEntity.Position,id,"work_sell");
    private sealed record Pin(string Database,Guid Guid,Guid Epoch,string Deployment,string Marker,string TraceDirectory);
    private static Pin Review(string cs,int document)
    {
        var b=new SqlConnectionStringBuilder(cs);
        using var manifest=JsonDocument.Parse(File.ReadAllText(Path.GetFullPath(Env(Manifest))));
        var root=manifest.RootElement;string Read(string key)=>root.GetProperty(key).GetString()??"";
        var guid=Guid.Parse(Read("DatabaseGuid"));var epoch=Guid.Parse(Read("Epoch"));var dep=Read("Deployment");
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {Flag,Manifest,"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_SUMMARY_GROUP_SAVE",UndoSparseFlag};
        var expected=UndoSparseRequested?UndoDatabase:Database;
        Need((UndoSparseRequested || Env(UndoSparseFlag)=="")&&RunRequested&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_SUMMARY_GROUP_SAVE")=="1"&&
            b.InitialCatalog==expected&&Read("Database")==expected&&Read("DataSource")==b.DataSource&&b.DataSource=="localhost"&&
            document==Document&&root.GetProperty("Document").GetInt32()==Document&&Env("GMC_COST_DOCUMENT")=="20066"&&
            guid!=Guid.Empty&&epoch!=Guid.Empty&&Guid.TryParseExact(dep,"N",out var deployed)&&deployed!=Guid.Empty&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var actualGuid)&&actualGuid==guid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var actualEpoch)&&actualEpoch==epoch&&Env("GMC_COST_DEPLOYMENT")==dep&&
            SqlRuntimeAdmission.Active&&StartupTrace.Enabled&&Path.IsPathFullyQualified(Env("GMC_SMETA_STARTUP_TRACE_DIR"))&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!=""),
            "explicit fresh company repeat identity and opt-in startup trace required");
        var marker=Path.Combine(Path.GetTempPath(),"GmcSmetaPilot_CompanyWorkRepeat_"+guid.ToString("N")+".consumed");
        Need(!File.Exists(marker),"already consumed, never replay");
        return new(expected,guid,epoch,dep,marker,Path.GetFullPath(Env("GMC_SMETA_STARTUP_TRACE_DIR")));
    }

    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Parent,string Collateral,Dictionary<long,SqlWriteValue> Sell);
    private static Native Read(string cs,string nonce,Pin pin)
    {
        var parent=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,pin.Database,pin.Guid,pin.Epoch,
            document:Document,objectId:Object,positions:Positions,includeNumberAdmission:true);
        Need(parent.IncomingBase==0,"incoming base changed");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var checkpoint=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(checkpoint.IsSameCompletedCheckpoint(parent.Cursor),"native graph/collateral read checkpoint differs");
        using var query=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.company_id=2 AND c.smr_mode=N'sum';
            SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY pr.position_id,pr.id;
            SELECT p.id,p.parent_id,p.stage_src,p.out_of_kp,pr.id,pr.cost_price,v.name,
                CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.positions q WHERE q.parent_id=p.id OR q.stage_src=p.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=p.id) THEN 1 ELSE 0 END)
            FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            LEFT JOIN dbo.procurement pr ON pr.position_id=p.id LEFT JOIN dbo.suppliers v ON v.id=pr.supplier_id
            WHERE s.contract_id=@doc AND s.id=@sys AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0 ORDER BY p.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        query.Parameters.AddWithValue("@doc",Document);query.Parameters.AddWithValue("@sys",SystemId);
        using var r=query.ExecuteReader();
        var sell=new Dictionary<long,SqlWriteValue>();
        var collateral=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            void Hash(int? count=null,bool positions=false)
            {
                writer.Write(r.FieldCount);var rows=0;
                while(r.Read())
                {
                    rows++;writer.Write(true);
                    if(positions)Need(sell.TryAdd(r.GetInt64(r.GetOrdinal("id")),V(r.IsDBNull(r.GetOrdinal("work_sell"))?null:r.GetValue(r.GetOrdinal("work_sell")))),"duplicate native row");
                    for(int i=0;i<r.FieldCount;i++)
                    {
                        var field=r.GetName(i);writer.Write(field);
                        if(!positions||field!="work_sell")SqlNativeValueWitness.WriteEvidence(writer,r,i);
                    }
                }
                writer.Write(false);Need(count is null||rows==count,"native collateral shape changed");
                Need(r.NextResult(),"native collateral packet incomplete");
            }
            Hash(1);Hash(Systems);Hash(Positions,positions:true);Hash();
            var seen=new List<long>();
            while(r.Read())
            {
                Need(r.IsDBNull(1)&&r.IsDBNull(2)&&(r.IsDBNull(3)||!r.GetBoolean(3))&&!r.IsDBNull(4)&&r.IsDBNull(5)&&
                    !r.IsDBNull(6)&&!string.IsNullOrWhiteSpace(r.GetString(6))&&r.GetBoolean(7),"selected full root procurement/dependency witness differs");
                seen.Add(r.GetInt64(0));
            }
            Need(seen.SequenceEqual(Ids)&&r.NextResult()&&r.Read()&&r.GetInt64(0)==parent.Journal&&!r.Read()&&!r.NextResult(),
                "targeted full native membership or journal differs");
        });
        r.Close();tx.Commit();return new(parent,collateral,sell);
    }

    private static string MoneyText(decimal v)=>Math.Abs(v)>=0.005m?Money.Format(v):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [MoneyText(mc),MoneyText(ms),MoneyText(wc),MoneyText(ws),MoneyText(mc+wc+oc),MoneyText(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>[row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,
        row.ShownMoney.Value.WCostText,row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        var pin=Review(cs,document);
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"runtime startup lease missing");
        var before=Read(cs,nonce,pin);
        Need(before.Parent.Journal==0&&before.Sell.Count==Positions&&Ids.All(id=>before.Sell[id].Value is null),"not pristine TVINS raw NULL sale group");
        object? S(string name)=>M(page,name);
        bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
            Equals(S("_visibleEstimateMode"),"summary")&&S("SummarySnapshotReady") is true&&S("_scopedCursor") is SqlWriteFeedCursor floor&&
            S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&ReferenceEquals(S("_scopedSummaryOwner"),floor)&&summary.IsCompletedContinuationOf(floor);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(string phase,Func<bool> until)
        {
            Program.PumpUntil(()=>Failed()||until(),phase);Need(!Failed()&&until(),phase+" failed, no replay");
        }
        var session=(Guid)S("_scopedSession")!;
        Need(!Failed()&&History().Length==0&&History(false).Length==0,"fresh WPF owner/history required");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;Wait("actual unfiltered company Summary",Ready);
        var pane=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=(DataGrid)pane.FindName("SummaryGrid");grid.UpdateLayout();
        var original=(CostSummaryData)S("_costSummaryData")!;
        var doc=(EstimateDocument)S("_estimate")!;var contractTotals=doc.Totals;
        var source=grid.ItemsSource;
        EstimateView.SummaryRow Header()=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==SystemId);
        EstimateView.SummaryRow Row(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow&&r.PositionId==id);
        var column=grid.Columns.Single(c=>c.SortMemberPath=="w_usell"&&c.Visibility==Visibility.Visible);
        Need(doc.SmrMode=="sum"&&!doc.MoneyFromStages&&!doc.Locked&&doc.ContractId==Document&&
            S("_summaryMode") is "kp"&&S("_summarySort") is "kp"&&S("_summaryMissingOn") is false&&
            S("_summarySelectedSystems") is HashSet<long>{Count:0}&&pane.FindName("SummarySearch") is TextBox {Text.Length:0}&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Parent.Cursor)&&
            original.Rows.Count==Roots&&original.Rows.Where(r=>r.SystemId==SystemId).Select(r=>r.Id).Order().SequenceEqual(Ids)&&
            Header().MemberIds.Order().SequenceEqual(Ids)&&!column.IsReadOnly&&Ids.All(id=>
                original.Rows.Single(r=>r.Id==id) is {UWsell:null,NowSell:true,ProcurementIdentityKnown:true,NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false}),
            "exact unfiltered company Work group not mounted");
        var frames=new[]{original,Expected(7m),Expected(9m)};
        CostSummaryData Expected(decimal rate)=>original with {Rows=original.Rows.Select(r=>Ids.Contains(r.Id)?
            r with {UWsell=rate,WSell=Money.Amount(r.Qty,rate,MidpointRounding.ToEven),NowSell=false}:r).ToArray()};
        int MarkerCount(string phase)=>Directory.Exists(pin.TraceDirectory)?Directory.GetFiles(pin.TraceDirectory,$"startup-{Environment.ProcessId}-*.csv")
            .SelectMany(File.ReadLines).Count(line=>line.Contains(","+phase+",",StringComparison.Ordinal)):0;
        int SparseMarkers()=>MarkerCount("summary_scoped_native_system_work_group_sparse");
        int HistoryMarkers()=>MarkerCount("estimate_scoped_summary_group_work_history_sparse_exact");
        int FullMarkers()=>MarkerCount("p0_native_full_fallback_enter");
        int markerBefore=SparseMarkers();
        bool Frame(int prefix,bool published=false)
        {
            var wanted=frames[prefix];var group=wanted.Rows.Where(r=>r.SystemId==SystemId).ToArray();
            if(!Header().MemberIds.Order().SequenceEqual(Ids)||Header().PreviewWorkSellText!=(prefix==0?"":Money.Format(prefix==1?7m:9m))||
                !Paint(Header()).SequenceEqual(Values(group.Sum(r=>r.MCost),group.Sum(r=>r.MSell),group.Sum(r=>r.WCost),group.Sum(r=>r.WSell)))||
                !Ids.All(id=>{var n=group.Single(r=>r.Id==id);return Paint(Row(id)).SequenceEqual(Values(n.MCost,n.MSell,n.WCost,n.WSell))&&
                    Row(id).PreviewWorkSellText==SummaryMoneyDisplay.Unit(n.UWsell,false,false).Text;}))return false;
            var amounts=CostSummaryAmounts.Calculate(wanted);
            var footer=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
            if(!Paint(footer).SequenceEqual(Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell)))return false;
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            if(!tiles.All(t=>pane.FindName(t.Item1) is TextBlock tile&&tile.Text==Money.Format(t.Item2)))return false;
            if(!published)return true;
            if(S("_costSummaryData") is not CostSummaryData actual||actual.Rows.Count!=Roots||
                S("_estimate") is not EstimateDocument current||current.Totals!=contractTotals)return false;
            var rows=actual.Rows.ToDictionary(r=>r.Id);
            return wanted.Rows.All(r=>rows.TryGetValue(r.Id,out var n)&&r.UWsell==n.UWsell&&r.WSell==n.WSell&&
                r.WCost==n.WCost&&r.MCost==n.MCost&&r.MSell==n.MSell&&r.Qty==n.Qty&&r.NativeProcurementId==n.NativeProcurementId&&
                r.FactPrice==n.FactPrice&&r.Fact==n.Fact);
        }
        Need(Frame(0,published:true),"original exact mounted native frame differs");
        using(var marker=new FileStream(pin.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(marker,new{pin.Database,pin.Guid,pin.Epoch,pin.Deployment,Document,Session=session,StartedUtc=DateTime.UtcNow});marker.Flush(true);
        }
        DataGridCell Cell()
        {
            var row=Header();grid.ScrollIntoView(row,column);grid.UpdateLayout();
            return ScopedEnterHarness.VisibleCell(grid,row,column)??throw new InvalidOperationException("actual group header cell not mounted");
        }
        void Gesture(string input)
        {
            var clock=Stopwatch.StartNew();var cell=Cell();var scroll=clock.Elapsed.TotalMilliseconds;clock.Restart();
            GridEditingChecks.Click(cell,1);
            Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,Header())&&ReferenceEquals(grid.CurrentCell.Column,column),"actual group click did not only select");
            var click=clock.Elapsed.TotalMilliseconds;clock.Restart();
            var typed=GridEditingChecks.TypeAtCell(cell,input);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            Need(typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input,"actual group first-key editor refused");
            var key=clock.Elapsed.TotalMilliseconds;int count=0;bool cancel=false;
            void End(object? _,DataGridCellEditEndingEventArgs e)
            {if(ReferenceEquals(e.Row.Item,Header())&&ReferenceEquals(e.Column,column)&&e.EditAction==DataGridEditAction.Commit){count++;cancel|=e.Cancel;}}
            grid.CellEditEnding+=End;clock.Restart();
            try{ScopedEnterHarness.Enter(grid,null);}finally{grid.CellEditEnding-=End;}
            var enter=clock.Elapsed.TotalMilliseconds;
            Need(count==1&&!cancel&&GridEditInteraction.EditingCellContent(grid) is null&&!Failed(),"actual group Enter refused");
            Console.WriteLine($"COMPANY_REPEAT_GESTURE value={input} scroll_ms={scroll:F2} click_ms={click:F2} first_key_ms={key:F2} enter_ms={enter:F2}");
        }
        SqlWritePreparedCommand[] Held()=>((System.Collections.IEnumerable?)M(S("_scopedCellBurst"),"Accepted"))?.Cast<object>()
            .Select(a=>(SqlWritePreparedCommand)M(a,"Command")!).ToArray()??[];
        SqlWritePreparedCommand[] accepted;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE p.id=@id AND p.system_id=@sys AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.work_sell IS NULL",conn,tx){CommandTimeout=5};
                var id=hold.Parameters.Add("@id",SqlDbType.BigInt);hold.Parameters.Add("@sys",SqlDbType.BigInt).Value=SystemId;
                foreach(var member in Ids){id.Value=member;Need(Convert.ToInt64(hold.ExecuteScalar())==member,"full exact native group not held");}
                Gesture("7");
                using var wait=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                bool blocked=false;var clock=Stopwatch.StartNew();
                Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(wait.ExecuteScalar())>0)||clock.ElapsedMilliseconds>3000,"actual native A wait");
                Need(blocked&&Held().Length==1&&!Failed(),"A not actually waiting on held native group");
                var cell=Cell();GridEditingChecks.Click(cell,1);GridEditingChecks.Click(cell,2);
                grid.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                Console.WriteLine($"COMPANY_REPEAT_PREVIOUS_EDITOR present={editor is not null} pending_text={(editor?.Text=="7")} focused={editor?.IsKeyboardFocusWithin} sql_wait={Convert.ToInt32(wait.ExecuteScalar())>0}");
                Need(editor is {IsKeyboardFocusWithin:true,IsReadOnly:false,Text:"7"},"exact previous actual editor unavailable");
                editor!.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(editor),Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.KeyDownEvent});
                Need(Held().Length==1&&GridEditInteraction.EditingCellContent(grid) is null,"Escape changed submitted A");
                Gesture("9");
                clock.Restart();
                Program.PumpUntil(()=>Failed()||Held().Length==2&&Frame(2)||clock.ElapsedMilliseconds>3000,"all group amounts before A release");
                accepted=Held();
                Need(accepted.Length==2&&accepted.All(x=>x.Adapter is SqlPurchasePriceKeyCommand n&&n.IsCompanySystemWorkSparseReadback&&
                    n.IndependentGroupOwner is {CompanyId:2}&&n.PositionIds.Order().SequenceEqual(Ids))&&
                    ((SqlPurchasePriceKeyCommand)accepted[1].Adapter).FollowsOwnedSummaryGroup((SqlPurchasePriceKeyCommand)accepted[0].Adapter)&&
                    SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups(accepted.Select(x=>(SqlPurchasePriceKeyCommand)x.Adapter)) is not null&&
                    Frame(2)&&!Failed()&&ReferenceEquals(grid.ItemsSource,source)&&History().Length==0&&Read(cs,nonce,pin).Parent.Journal==0&&
                    Convert.ToInt32(wait.ExecuteScalar())>0,"two real held exact company group tickets/frame not accepted");
                Console.WriteLine("COMPANY_REPEAT_PREACK actual_wait=true group_members=8 accepted=2 journal=0 exact_frame=true");
            }
            finally{tx.Rollback();}
        }
        var settle=Stopwatch.StartNew();Wait("two real work group writes settled",()=>Ready()&&History().Length==2);
        Console.WriteLine($"COMPANY_REPEAT_SETTLE ms={settle.Elapsed.TotalMilliseconds:F2} sparse_markers={SparseMarkers()-markerBefore}");
        var saved=History();Need(saved.Select(h=>h.Command).SequenceEqual(accepted),"actual accepted history differs");
        var ops=new HashSet<Guid>();
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int index,bool inverse)
        {
            var (cmd,result)=step;var receipt=result.Receipt;
            object? prior=index==0?null:7d;object? desired=index==0?7d:9d;
            if(inverse)(prior,desired)=(desired,prior);
            Need(cmd.Adapter is SqlPurchasePriceKeyCommand work&&work.Field==SqlPositionNumericField.WorkSell&&work.MatchesOwnedGroupComposition(Ids)&&
                cmd.Intent.Changes.Count==Ids.Length&&cmd.Intent.Changes.Select(x=>x.Target).ToHashSet().SetEquals(Ids.Select(Target))&&
                cmd.Intent.Changes.All(c=>c.Expected.Equals(V(prior))&&c.Desired.Equals(V(desired)))&&
                ops.Add(cmd.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result)&&receipt is not null&&
                receipt.Changes.SequenceEqual(cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))),"exact real own group receipt differs");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var query=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            query.Parameters.AddWithValue("@op",cmd.Intent.OperationId);query.Parameters.AddWithValue("@session",session);
            using var r=query.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&
                r.GetByte(2)==1&&!r.IsDBNull(3)&&SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"durable group receipt differs");
        }
        void Actual(int prefix,int journal)
        {
            var image=Read(cs,nonce,pin);
            var graph=before.Parent.Graph;
            foreach(var d in saved.Take(prefix).SelectMany(w=>w.Command.Intent.Changes))graph=graph.ProjectCell(d);
            var expected=before.Sell.ToDictionary();
            foreach(var d in saved.Take(prefix).SelectMany(w=>w.Command.Intent.Changes))expected[d.Target.Id]=d.Desired;
            Need(image.Parent.Journal==journal&&image.Collateral==before.Collateral&&SqlLinkedFinancialGraph.Same(image.Parent.Graph,graph)&&
                image.Sell.Count==expected.Count&&expected.All(x=>image.Sell.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"exact native graph/collateral not restored");
        }
        Receipt(saved[0],0,false);Receipt(saved[1],1,false);Actual(2,2);
        bool forwardSparse=SparseMarkers()-markerBefore==1;bool visible=Frame(2,published:true);bool historySparse=true;
        // Safely restore the actual applied prefix even if sparse publication
        // was missing (do not identify a full fallback as successful).
        for(var i=1;i>=0;i--)
        {
            int prefix=i;var button=(Button)page.FindName("UndoButton");Need(button.IsEnabled,"actual own group undo unavailable");
            var sparseBefore=SparseMarkers();var historyBefore=HistoryMarkers();var fullBefore=FullMarkers();
            var undoClock=Stopwatch.StartNew();
            CostTabToolbarChecks.Click(button);Wait("actual group inverse settled",()=>Ready()&&History().Length==prefix&&History(false).Length==2-prefix);
            var undoMs=undoClock.Elapsed.TotalMilliseconds;
            var sparseDelta=SparseMarkers()-sparseBefore;
            var historyDelta=HistoryMarkers()-historyBefore;
            var fullDelta=FullMarkers()-fullBefore;
            if(UndoSparseRequested)historySparse&=prefix==1?
                sparseDelta==1&&historyDelta==1&&fullDelta==0:
                sparseDelta==0&&historyDelta==0&&fullDelta==1;
            Receipt(History(false)[^1],i,true);Actual(prefix,4-prefix);visible&=Frame(prefix,published:true);
            Console.WriteLine($"COMPANY_REPEAT_UNDO prefix={prefix} native_exact=true visible={visible} elapsed_ms={undoMs:F2} sparse={sparseDelta} history_sparse={historyDelta} full={fullDelta}");
        }
        Need(forwardSparse&&visible&&historySparse,"native group repeat restored, but sparse publish/history or mounted amounts not exact");
        if(UndoSparseRequested)Console.WriteLine("PASS COMPANY_GROUP_WORK_HISTORY 9->7 one selected sparse receipt, 7->NULL one ordinary full fallback, all native J4 restored");
        Console.WriteLine("PASS COMPANY_SUMMARY_GROUP_REPEAT full B1 8 members, company2, own J4, A+B before native ACK, group sparse published=1, native and mounted full graph restored");
        return 0;
    }
}
