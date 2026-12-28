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
    private const string InterleaveFlag="GMC_INPUT_COMPANY_SUMMARY_GROUP_WORK_INTERLEAVE";
    private const string InterleaveDatabase="GmcSmetaPilot_Test_Dot_CompanyWorkInterleaveSell_20261229A";
    private const string UnpreparedFlag="GMC_INPUT_COMPANY_SUMMARY_GROUP_WORK_UNPREPARED";
    private const string UnpreparedDatabase="GmcSmetaPilot_Test_Dot_CompanyWorkUnpreparedSell_20261229A";
    private static bool UndoSparseRequested=>Env(UndoSparseFlag)=="1";
    private static bool InterleaveRequested=>Env(InterleaveFlag)=="sell-cost-sell";
    private static bool UnpreparedRequested=>Env(UnpreparedFlag)=="1";
    private static readonly double[] OriginalCosts=[1300d,1300d,1300d,10000d,500d,2600d,1300d,3600d];
    private static readonly double[] OriginalQuantities=[2d,4d,2d,2d,24d,1d,2d,1d];
    private const int Document=20066,Object=10016,Positions=1248,Systems=90,Roots=431;
    private const long SystemId=32559;
    private static readonly long[] Ids=[57173,57338,57545,57958,57967,58122,58123,81191];
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private static string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("COMPANY_SUMMARY_GROUP_REPEAT: "+why);}
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    private sealed record Pin(string Database,Guid Guid,Guid Epoch,string Deployment,string Marker,string TraceDirectory);
    private static Pin Review(string cs,int document)
    {
        var b=new SqlConnectionStringBuilder(cs);
        using var manifest=JsonDocument.Parse(File.ReadAllText(Path.GetFullPath(Env(Manifest))));
        var root=manifest.RootElement;string Read(string key)=>root.GetProperty(key).GetString()??"";
        var guid=Guid.Parse(Read("DatabaseGuid"));var epoch=Guid.Parse(Read("Epoch"));var dep=Read("Deployment");
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {Flag,Manifest,"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_SUMMARY_GROUP_SAVE",UndoSparseFlag,InterleaveFlag,UnpreparedFlag};
        var expected=UnpreparedRequested?UnpreparedDatabase:InterleaveRequested?InterleaveDatabase:UndoSparseRequested?UndoDatabase:Database;
        Need((UndoSparseRequested || Env(UndoSparseFlag)=="")&&(InterleaveRequested||Env(InterleaveFlag)=="")&&
            (Env(UnpreparedFlag)==""||UnpreparedRequested&&InterleaveRequested)&&
            !(UndoSparseRequested&&InterleaveRequested)&&RunRequested&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_SUMMARY_GROUP_SAVE")=="1"&&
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

    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Parent,string Collateral,Dictionary<long,SqlWriteValue> Sell,
        Dictionary<long,SqlWriteValue> Cost);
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
        var sell=new Dictionary<long,SqlWriteValue>();var cost=new Dictionary<long,SqlWriteValue>();
        var collateral=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            void Hash(int? count=null,bool positions=false)
            {
                writer.Write(r.FieldCount);var rows=0;
                while(r.Read())
                {
                    rows++;writer.Write(true);
                    if(positions)
                    {
                        var id=r.GetInt64(r.GetOrdinal("id"));
                        SqlWriteValue Raw(string field){var column=r.GetOrdinal(field);return V(r.IsDBNull(column)?null:r.GetValue(column));}
                        Need(sell.TryAdd(id,Raw("work_sell"))&&cost.TryAdd(id,Raw("work_cost")),"duplicate native row");
                    }
                    for(int i=0;i<r.FieldCount;i++)
                    {
                        var field=r.GetName(i);writer.Write(field);
                        // Interleaving owns both raw work maps; every other
                        // position field is still immutable collateral.
                        if(!positions||field!="work_sell"&&(!InterleaveRequested||field!="work_cost"))SqlNativeValueWitness.WriteEvidence(writer,r,i);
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
        r.Close();tx.Commit();return new(parent,collateral,sell,cost);
    }

    private static string MoneyText(decimal v)=>Math.Abs(v)>=0.005m?Money.Format(v):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [MoneyText(mc),MoneyText(ms),MoneyText(wc),MoneyText(ws),MoneyText(mc+wc+oc),MoneyText(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>[row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,
        row.ShownMoney.Value.WCostText,row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        var pin=Review(cs,document);
        var interleave=InterleaveRequested;var unprepared=UnpreparedRequested;
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"runtime startup lease missing");
        var before=Read(cs,nonce,pin);
        Need(before.Parent.Journal==0&&before.Sell.Count==Positions&&before.Cost.Count==Positions&&Ids.All(id=>before.Sell[id].Value is null),"not pristine TVINS raw NULL sale group");
        if(interleave)Need(Ids.Select((id,i)=>before.Cost[id].Equals(V(OriginalCosts[i]))&&
            before.Parent.Graph.Cells[Target(id,"qty")].Equals(V(OriginalQuantities[i]))&&
            before.Parent.Graph.Cells[Target(id,"work_price")].Value is null).All(x=>x),"exact original TVINS cost/qty/work-price differs");
        (string Field,double Rate)[] steps=interleave?[("work_sell",7d),("work_cost",9d),("work_sell",0d)]:
            [("work_sell",7d),("work_sell",9d)];
        var projectedSell=before.Sell.ToDictionary();var projectedCost=before.Cost.ToDictionary();
        var expectedChanges=steps.Select(step=>
        {
            var values=step.Field=="work_cost"?projectedCost:projectedSell;
            return Ids.Select(id=>{var old=values[id];var next=V(step.Rate);values[id]=next;return new SqlWriteChange(Target(id,step.Field),old,next);}).ToArray();
        }).ToArray();
        int nSteps=steps.Length;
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
        var costColumn=interleave?grid.Columns.Single(c=>c.SortMemberPath=="w_ucost"&&c.Visibility==Visibility.Visible):column;
        Need(doc.SmrMode=="sum"&&!doc.MoneyFromStages&&!doc.Locked&&doc.ContractId==Document&&
            S("_summaryMode") is "kp"&&S("_summarySort") is "kp"&&S("_summaryMissingOn") is false&&
            S("_summarySelectedSystems") is HashSet<long>{Count:0}&&pane.FindName("SummarySearch") is TextBox {Text.Length:0}&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Parent.Cursor)&&
            original.Rows.Count==Roots&&original.Rows.Where(r=>r.SystemId==SystemId).Select(r=>r.Id).Order().SequenceEqual(Ids)&&
            Header().MemberIds.Order().SequenceEqual(Ids)&&!column.IsReadOnly&&(!interleave||!costColumn.IsReadOnly)&&Ids.All(id=>
                original.Rows.Single(r=>r.Id==id) is {UWsell:null,NowSell:true,ProcurementIdentityKnown:true,NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false})&&
            (!interleave||Ids.Select((id,i)=>original.Rows.Single(r=>r.Id==id) is {} row&&
                row.UWcost==Money.FromDouble(OriginalCosts[i])&&row.Qty==Money.FromDouble(OriginalQuantities[i])&&!row.NowCost).All(x=>x)),
            "exact unfiltered company Work group not mounted");
        var initialCostHeader=Header().PreviewWorkCostText;const string initialSellHeader="";
        var frames=new CostSummaryData[nSteps+1];frames[0]=original;
        for(int i=0;i<nSteps;i++)
        {
            var step=steps[i];var rate=Money.FromDouble(step.Rate);
            frames[i+1]=frames[i] with {Rows=frames[i].Rows.Select(r=>!Ids.Contains(r.Id)?r:
                step.Field=="work_cost"
                    ?r with {UWcost=rate,WCost=Money.Amount(r.Qty,rate,MidpointRounding.ToEven),NowCost=false}
                    :r with {UWsell=rate,WSell=Money.Amount(r.Qty,rate,MidpointRounding.ToEven),NowSell=false}).ToArray()};
        }
        string HeaderRate(string field,int prefix)
        {
            var last=steps.Take(prefix).LastOrDefault(step=>step.Field==field);
            return last.Field is null?field=="work_cost"?initialCostHeader:initialSellHeader:
                last.Rate==0d?"":Money.Format(Money.FromDouble(last.Rate));
        }
        int MarkerCount(string phase)=>Directory.Exists(pin.TraceDirectory)?Directory.GetFiles(pin.TraceDirectory,$"startup-{Environment.ProcessId}-*.csv")
            .SelectMany(File.ReadLines).Count(line=>line.Contains(","+phase+",",StringComparison.Ordinal)):0;
        int SparseMarkers()=>MarkerCount("summary_scoped_native_system_work_group_sparse");
        int HistoryMarkers()=>MarkerCount("estimate_scoped_summary_group_work_history_sparse_exact");
        int FullMarkers()=>MarkerCount("p0_native_full_fallback_enter");
        int markerBefore=SparseMarkers(),fullBeforeForward=FullMarkers(),groupBefore=MarkerCount("ordinary_summary_group_native_readback_exact");
        bool Frame(int prefix,bool published=false)
        {
            var wanted=frames[prefix];var group=wanted.Rows.Where(r=>r.SystemId==SystemId).ToArray();
            if(!Header().MemberIds.Order().SequenceEqual(Ids)||Header().PreviewWorkSellText!=HeaderRate("work_sell",prefix)||
                interleave&&Header().PreviewWorkCostText!=HeaderRate("work_cost",prefix)||
                !Paint(Header()).SequenceEqual(Values(group.Sum(r=>r.MCost),group.Sum(r=>r.MSell),group.Sum(r=>r.WCost),group.Sum(r=>r.WSell)))||
                !Ids.All(id=>{var n=group.Single(r=>r.Id==id);return Paint(Row(id)).SequenceEqual(Values(n.MCost,n.MSell,n.WCost,n.WSell))&&
                    Row(id).PreviewWorkSellText==SummaryMoneyDisplay.Unit(n.UWsell,false,false).Text&&
                    (!interleave||Row(id).PreviewWorkCostText==SummaryMoneyDisplay.Unit(n.UWcost,false,false).Text);}))return false;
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
                (!interleave||r.UWcost==n.UWcost&&r.NowCost==n.NowCost&&r.NowSell==n.NowSell)&&
                r.WCost==n.WCost&&r.MCost==n.MCost&&r.MSell==n.MSell&&r.Qty==n.Qty&&r.NativeProcurementId==n.NativeProcurementId&&
                r.FactPrice==n.FactPrice&&r.Fact==n.Fact);
        }
        Need(Frame(0,published:true),"original exact mounted native frame differs");
        if(unprepared)
        {
            foreach(var which in new[]{column,costColumn}){grid.ScrollIntoView(Header(),which);grid.UpdateLayout();}
            Need(new[]{column,costColumn}.All(which=>ScopedEnterHarness.VisibleCell(grid,Header(),which) is not null),
                "both actual company no-pump group cells must be mounted simultaneously");
        }
        using(var marker=new FileStream(pin.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(marker,new{pin.Database,pin.Guid,pin.Epoch,pin.Deployment,Document,Session=session,StartedUtc=DateTime.UtcNow});marker.Flush(true);
        }
        DataGridCell Cell(DataGridColumn which)
        {
            var row=Header();
            if(!unprepared){grid.ScrollIntoView(row,which);grid.UpdateLayout();}
            return ScopedEnterHarness.VisibleCell(grid,row,which)??throw new InvalidOperationException("actual group header cell not mounted");
        }
        void Gesture(string input,DataGridColumn which,string? pendingRaw=null)
        {
            var clock=Stopwatch.StartNew();var cell=Cell(which);var scroll=clock.Elapsed.TotalMilliseconds;clock.Restart();
            GridEditingChecks.Click(cell,1);
            Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,Header())&&ReferenceEquals(grid.CurrentCell.Column,which),"actual group click did not only select");
            var click=clock.Elapsed.TotalMilliseconds;clock.Restart();
            var typed=GridEditingChecks.TypeAtCell(cell,input);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            Need(typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input,"actual group first-key editor refused");
            if(pendingRaw is not null)
            {
                var captured=S("_scopedSummaryInlineEdit");
                Need(Equals(M(captured,"NativeLiteral"),pendingRaw)&&M(captured,"GroupRateRepeat") is true,
                    "actual immediate repeated company editor did not capture latest unprepared raw literal");
                Console.WriteLine($"COMPANY_LOCAL_EDITOR field={which.SortMemberPath} previous_literal={pendingRaw} focused={editor?.IsKeyboardFocusWithin}");
            }
            var key=clock.Elapsed.TotalMilliseconds;int count=0;bool cancel=false;
            void End(object? _,DataGridCellEditEndingEventArgs e)
            {if(ReferenceEquals(e.Row.Item,Header())&&ReferenceEquals(e.Column,which)&&e.EditAction==DataGridEditAction.Commit){count++;cancel|=e.Cancel;}}
            grid.CellEditEnding+=End;clock.Restart();
            try{ScopedEnterHarness.Enter(grid,null);}finally{grid.CellEditEnding-=End;}
            var enter=clock.Elapsed.TotalMilliseconds;
            Need(count==1&&!cancel&&GridEditInteraction.EditingCellContent(grid) is null&&!Failed(),"actual group Enter refused");
            Console.WriteLine($"COMPANY_REPEAT_GESTURE field={which.SortMemberPath} value={input} scroll_ms={scroll:F2} click_ms={click:F2} first_key_ms={key:F2} enter_ms={enter:F2}");
        }
        SqlWritePreparedCommand[] Held()=>((System.Collections.IEnumerable?)M(S("_scopedCellBurst"),"Accepted"))?.Cast<object>()
            .Select(a=>(SqlWritePreparedCommand)M(a,"Command")!).ToArray()??[];
        SqlWritePreparedCommand[] accepted;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE p.id=@id AND p.system_id=@sys AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.work_sell IS NULL"+
                    (interleave?" AND p.work_cost=@cost":""),conn,tx){CommandTimeout=5};
                var id=hold.Parameters.Add("@id",SqlDbType.BigInt);hold.Parameters.Add("@sys",SqlDbType.BigInt).Value=SystemId;
                var heldCost=interleave?hold.Parameters.Add("@cost",SqlDbType.Float):null;
                for(int i=0;i<Ids.Length;i++){id.Value=Ids[i];if(heldCost is not null)heldCost.Value=OriginalCosts[i];
                    Need(Convert.ToInt64(hold.ExecuteScalar())==Ids[i],"full exact native group not held");}
                if(unprepared)
                {
                    (string Field,string Input)[] local=steps.Select(g=>(g.Field,g.Rate.ToString(CultureInfo.InvariantCulture))).ToArray();
                    Gesture("7",column);RuntimeSummaryGroupWorkBurstChecks.AssertLocalWorkPrefix(page,local,1);
                    Gesture("9",costColumn);RuntimeSummaryGroupWorkBurstChecks.AssertLocalWorkPrefix(page,local,2);
                    Gesture("0",column,pendingRaw:"7");RuntimeSummaryGroupWorkBurstChecks.AssertLocalWorkPrefix(page,local,3);
                }
                else Gesture("7",column);
                using var wait=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                bool blocked=false;var clock=Stopwatch.StartNew();
                Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(wait.ExecuteScalar())>0)||clock.ElapsedMilliseconds>3000,"actual native A wait");
                Need(blocked&&(unprepared?Held().Length>=1:Held().Length==1)&&!Failed(),"A not actually waiting on held native group");
                void PendingEditor(DataGridColumn which,string expected,int count)
                {
                    var cell=Cell(which);GridEditingChecks.Click(cell,1);GridEditingChecks.Click(cell,2);
                    grid.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    var nativeWait=Convert.ToInt32(wait.ExecuteScalar())>0;
                    Console.WriteLine($"COMPANY_REPEAT_PREVIOUS_EDITOR field={which.SortMemberPath} present={editor is not null} pending_text={(editor?.Text==expected)} text={JsonSerializer.Serialize(editor?.Text)} focused={editor?.IsKeyboardFocusWithin} sql_wait={nativeWait}");
                    Need(editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==expected&&nativeWait,"exact previous actual editor unavailable");
                    editor!.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(editor),Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.KeyDownEvent});
                    Need(Held().Length==count&&GridEditInteraction.EditingCellContent(grid) is null,"Escape changed submitted prefix");
                }
                if(interleave&&!unprepared)
                {
                    Gesture("9",costColumn);
                    clock.Restart();Program.PumpUntil(()=>Failed()||Held().Length==2&&Frame(2)||clock.ElapsedMilliseconds>3000,"two literal fields held before real ACK");
                    Need(Held().Length==2&&!Failed()&&Frame(2),"opposite literal system cost ticket not accepted");
                    PendingEditor(column,"7",2);PendingEditor(costColumn,"9",2);
                    Gesture("0",column);
                }
                else if(!unprepared)
                {
                    PendingEditor(column,"7",1);
                    Gesture("9",column);
                }
                clock.Restart();
                Program.PumpUntil(()=>Failed()||Held().Length==nSteps&&Frame(nSteps)||clock.ElapsedMilliseconds>3000,"all group amounts before A release");
                accepted=Held();
                Need(accepted.Length==nSteps&&accepted.All(x=>x.Adapter is SqlPurchasePriceKeyCommand n&&
                    (interleave?n.IsOrderedCompleteSummarySystemWorkRate:n.IsCompanySystemWorkSparseReadback)&&
                    n.IndependentGroupOwner is {CompanyId:2}&&n.PositionIds.Order().SequenceEqual(Ids))&&
                    accepted.Select((cmd,i)=>cmd.Intent.Changes.SequenceEqual(expectedChanges[i])&&cmd.Intent.AtomicGroupId is not null).All(x=>x),
                    "exact company source writers differ");
                var writers=accepted.Select(x=>(SqlPurchasePriceKeyCommand)x.Adapter).ToArray();
                bool lineage;
                if(interleave)
                {
                    var reservations=((System.Collections.IEnumerable?)M(M(S("_scopedCellBurst"),"SummaryGroupLane"),"Reservations"))?.Cast<object>().ToArray()??[];
                    var dependencies=reservations.Select(r=>((System.Collections.IEnumerable?)M(r,"SerialPredecessors"))?.Cast<object>().ToArray()??[]).ToArray();
                    lineage=writers[1].CanComposeIndependentSummaryGroupWith(writers[0])&&writers[2].CanComposeIndependentSummaryGroupWith(writers[1])&&
                        writers[2].FollowsOwnedSummaryGroup(writers[0])&&!writers[2].FollowsOwnedSummaryGroup(writers[1])&&
                        !accepted[0].DomainScope.ConflictsWith(accepted[1].DomainScope)&&accepted[0].DomainScope.ConflictsWith(accepted[2].DomainScope)&&
                        !accepted[1].DomainScope.ConflictsWith(accepted[2].DomainScope)&&dependencies.Length==3&&dependencies[0].Length==0&&dependencies[1].Length==0&&
                        dependencies[2] is [var prior]&&ReferenceEquals(M(prior,"Command"),accepted[0])&&
                        SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups(writers) is null;
                }
                else lineage=writers[1].FollowsOwnedSummaryGroup(writers[0])&&SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups(writers) is not null;
                Need(lineage&&Frame(nSteps)&&!Failed()&&ReferenceEquals(grid.ItemsSource,source)&&History().Length==0&&Read(cs,nonce,pin).Parent.Journal==0&&
                    Convert.ToInt32(wait.ExecuteScalar())>0,"real held exact company group tickets/frame not accepted");
                Console.WriteLine($"COMPANY_REPEAT_PREACK actual_wait=true group_members=8 accepted={nSteps} journal=0 exact_frame=true interleave={interleave}");
            }
            finally{tx.Rollback();}
        }
        var settle=Stopwatch.StartNew();Wait("real complete work group writes settled",()=>Ready()&&History().Length==nSteps);
        var forwardSparseMarkers=SparseMarkers()-markerBefore;var forwardFullMarkers=FullMarkers()-fullBeforeForward;
        var forwardGroupProof=MarkerCount("ordinary_summary_group_native_readback_exact")-groupBefore;
        Console.WriteLine($"COMPANY_REPEAT_SETTLE ms={settle.Elapsed.TotalMilliseconds:F2} sparse_markers={forwardSparseMarkers} full={forwardFullMarkers} exact_full_group={forwardGroupProof}");
        var saved=History();Need(saved.Select(h=>h.Command).SequenceEqual(accepted),"actual accepted history differs");
        var ops=new HashSet<Guid>();
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int index,bool inverse)
        {
            var (cmd,result)=step;var receipt=result.Receipt;
            var expected=expectedChanges[index].Select(c=>inverse?new SqlWriteChange(c.Target,c.Desired,c.Expected):c).ToArray();
            Need(cmd.Adapter is SqlPurchasePriceKeyCommand work&&SqlPositionNumericPolicy.Column(work.Field)==steps[index].Field&&work.MatchesOwnedGroupComposition(Ids)&&
                cmd.Intent.Changes.SequenceEqual(expected)&&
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
            var expected=before.Sell.ToDictionary();var expectedCost=before.Cost.ToDictionary();
            foreach(var d in saved.Take(prefix).SelectMany(w=>w.Command.Intent.Changes))
                (d.Target.Field=="work_cost"?expectedCost:expected)[d.Target.Id]=d.Desired;
            Need(image.Parent.Journal==journal&&image.Collateral==before.Collateral&&SqlLinkedFinancialGraph.Same(image.Parent.Graph,graph)&&
                image.Sell.Count==expected.Count&&expected.All(x=>image.Sell.TryGetValue(x.Key,out var value)&&value.Equals(x.Value))&&
                image.Cost.Count==expectedCost.Count&&expectedCost.All(x=>image.Cost.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),
                "exact native graph/collateral not restored");
        }
        for(int i=0;i<nSteps;i++)Receipt(saved[i],i,false);Actual(nSteps,nSteps);
        bool forwardPath=interleave?forwardSparseMarkers==0&&forwardFullMarkers==1&&forwardGroupProof==1:forwardSparseMarkers==1;
        bool visible=Frame(nSteps,published:true);bool historySparse=true;
        // Safely restore the actual applied prefix even if sparse publication
        // was missing (do not identify a full fallback as successful).
        for(var i=nSteps-1;i>=0;i--)
        {
            int prefix=i;var button=(Button)page.FindName("UndoButton");Need(button.IsEnabled,"actual own group undo unavailable");
            var sparseBefore=SparseMarkers();var historyBefore=HistoryMarkers();var fullBefore=FullMarkers();
            var undoClock=Stopwatch.StartNew();
            CostTabToolbarChecks.Click(button);Wait("actual group inverse settled",()=>Ready()&&History().Length==prefix&&History(false).Length==nSteps-prefix);
            var undoMs=undoClock.Elapsed.TotalMilliseconds;
            var sparseDelta=SparseMarkers()-sparseBefore;
            var historyDelta=HistoryMarkers()-historyBefore;
            var fullDelta=FullMarkers()-fullBefore;
            if(UndoSparseRequested)historySparse&=prefix==1?
                sparseDelta==1&&historyDelta==1&&fullDelta==0:
                sparseDelta==0&&historyDelta==0&&fullDelta==1;
            Receipt(History(false)[^1],i,true);Actual(prefix,nSteps*2-prefix);visible&=Frame(prefix,published:true);
            Console.WriteLine($"COMPANY_REPEAT_UNDO prefix={prefix} native_exact=true visible={visible} elapsed_ms={undoMs:F2} sparse={sparseDelta} history_sparse={historyDelta} full={fullDelta}");
        }
        Need(forwardPath&&visible&&historySparse,"native group restored, but required read path/history or mounted amounts not exact");
        if(interleave){Console.WriteLine($"PASS COMPANY_SUMMARY_GROUP_WORK_INTERLEAVE sell-cost-sell same B1 8 members, own J6, unprepared={unprepared} overlapping fields pre-ACK, exact full native read (no sparse grant), native and mounted full graph restored");return 0;}
        if(UndoSparseRequested)Console.WriteLine("PASS COMPANY_GROUP_WORK_HISTORY 9->7 one selected sparse receipt, 7->NULL one ordinary full fallback, all native J4 restored");
        Console.WriteLine("PASS COMPANY_SUMMARY_GROUP_REPEAT full B1 8 members, company2, own J4, A+B before native ACK, group sparse published=1, native and mounted full graph restored");
        return 0;
    }
}
