using System.Collections;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

// Exact disposable restored source only. Never replay a mutation attempt.
// The existing native UI admission is authoritative, not the inventory witness.
internal static partial class RuntimeKsVolumeFinalQaChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_KsVolume_20261227A",Deployment="511d6db71c1541d6908efa7eaa475116";
    private static readonly Guid DatabaseGuid=Guid.Parse("2afa0711-4ca8-4930-82c2-a6c5965d16ca"),Epoch=Guid.Parse("0f47699f-2cb4-44a1-abd2-5e256ae943cc");
    private const int Document=10,ObjectId=7,Company=2,Agreement=4,PositionCount=949;
    private const long Act=6,Position=3590,Line=482,SystemId=360;
    private const decimal Before=1m,Full=2m;
    private const int LineCount=547;
    private const string Form="dns",Kind="main",SmrMode="sum";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Need(bool ok,string reason){if(!ok)throw new InvalidOperationException("FINAL_KS_VOLUME: "+reason);}
    private static void Click(Button b)
    {Need(b.IsEnabled&&b.IsVisible,"actual button inaccessible "+b.Name);((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();}
    private static void Click(MenuItem i)
    {Need(i.IsEnabled&&i.Tag is not null,"actual item inaccessible or no captured owner "+i.Name);((IInvokeProvider)new MenuItemAutomationPeer(i).GetPattern(PatternInterface.Invoke)!).Invoke();}
    private sealed record Native(Dictionary<(string Table,long Id,string Field),SqlWriteValue> Cells,SqlServerActs.ActInfo Act,SqlWriteFeedCursor Cursor,long Journal,int Lines);
    private static Native Read(string cs,string nonce,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? step=null,Guid? session=null)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);SqlRuntimeAdmission.RequireEpoch(Epoch);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch)
                THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",DatabaseGuid);verify.Parameters.AddWithValue("@deployment",Deployment);verify.Parameters.AddWithValue("@epoch",Epoch);
            Need(verify.ExecuteScalar() is true,"exact fixture identity changed");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);Need(!cursor.IsPartial&&cursor.ProtocolEpoch==Epoch,"native cursor is partial/foreign");
        var cells=new Dictionary<(string Table,long Id,string Field),SqlWriteValue>();
        void Capture(string table,string sql)
        {
            using var cmd=new SqlCommand(sql,conn,tx);cmd.Parameters.AddWithValue("@doc",Document);using var reader=cmd.ExecuteReader();
            while(reader.Read())
            {
                var id=SqlInteger.ReadInt64(reader,0);
                for(int i=1;i<reader.FieldCount;i++)cells.Add((table,id,reader.GetName(i)),SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i)));
            }
        }
        // Every native owner act-line column; all other acts/positions/systems
        // in that same document, not only the selected logical quantity.
        Capture("line","SELECT al.id,al.act_id,al.position_id,al.qty,al.qty_formula,al.price,al.work_price FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id WHERE a.contract_id=@doc ORDER BY al.id");
        Capture("act","SELECT id,contract_id,number,[date],period_from,period_to,signed,smr_amount,transport_amount,pnr_amount,rows_exact,gross_adjustment_cents,discount_percent,discount_override,manual_total_cents,section_amounts_json,smr_by_system,ds_no,ds_date,ds_extra FROM dbo.acts WHERE contract_id=@doc ORDER BY id");
        Capture("position","SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.qty,p.price,p.work_price,p.out_of_kp,p.formulas,p.extra_json FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id");
        Capture("system","SELECT id,contract_id,stage_sys_src,[order],name FROM dbo.systems WHERE contract_id=@doc ORDER BY id");
        Capture("contract","SELECT id,object_id,company_id,kind,form,locked,stage_of,stage_rest,agreement_id,base_contract_id,smr_mode,vat_rate FROM dbo.contracts WHERE id=@doc");
        var act=SqlServerActs.ActsOfVersion(conn,Document,tx,32).Single(a=>a.Id==Act&&a.ContractId==Document);
        if(step is {} applied)GmcSmeta.App.Checks.RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session!.Value,applied.Command.Intent,applied.Result);
        using var j=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);long journal=Convert.ToInt64(j.ExecuteScalar(),CultureInfo.InvariantCulture);
        int count=cells.Where(p=>p.Key.Table=="line"&&p.Key.Field=="act_id"&&Convert.ToInt64(p.Value.Value)==Act).Count();
        tx.Commit();return new(cells,act,cursor,journal,count);
    }
    private static void VerifyRaw(Native baseline,Native current,decimal expected,long journal)
    {
        Need(current.Journal==journal&&current.Lines==LineCount&&current.Cells.Count==baseline.Cells.Count,"native line membership or journal differs");
        foreach(var (key,old) in baseline.Cells)
        {
            var desired=key==("line",Line,"qty")?SqlWriteValue.From((double)expected):old;
            Need(current.Cells.TryGetValue(key,out var actual)&&actual.Equals(desired),"unexpected native side effect "+key);
        }
    }
    internal static int Run(string manifestPath)
    {
        Application? app=null;Window? host=null;string? scratch=null;var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact reviewed disposable copy only");
            string marker=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,"finalQAKsVolume-attempt.json");
            Need(!File.Exists(marker)&&Before>0m&&Full>Before,"consumed fixture or unreviewed candidate");
            var target=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);
            Need(doc.ObjectId==ObjectId&&doc.CompanyId==Company&&doc.Kind==Kind&&!doc.IsStage&&!doc.StageRest&&doc.BaseContractId is null&&
                doc.LegalIdentity?.AgreementId==Agreement&&doc.Positions==PositionCount,"exact reviewed legal candidate not admitted");
            var baseline=Read(cs,lease.Nonce);
            Need(baseline.Journal==0&&baseline.Act is {Signed:false,Lines:LineCount,GrossAdjustmentCents:0,DiscountOverride:false,ManualTotalCents:-1,SectionAmountsJson:"",SmrBySystem:false}&&baseline.Lines==LineCount&&
                baseline.Cells[("line",Line,"qty")].MatchesNative((double)Before)&&
                Convert.ToInt64(baseline.Cells[("line",Line,"act_id")].Value)==Act&&Convert.ToInt64(baseline.Cells[("line",Line,"position_id")].Value)==Position&&
                baseline.Cells[("line",Line,"qty_formula")].MatchesNative("")&&baseline.Cells[("contract",Document,"form")].MatchesNative(Form)&&
                baseline.Cells[("contract",Document,"smr_mode")].MatchesNative(SmrMode)&&
                baseline.Cells[("line",Line,"price")].MatchesNative(840.98d)&&baseline.Cells[("line",Line,"price")].Equals(baseline.Cells[("position",Position,"price")])&&
                baseline.Cells[("line",Line,"work_price")].MatchesNative(0d)&&baseline.Cells[("position",Position,"work_price")].MatchesNative(null)&&
                Convert.ToInt64(baseline.Cells[("position",Position,"system_id")].Value)==SystemId&&
                baseline.Cells[("position",Position,"parent_id")].MatchesNative(null)&&baseline.Cells[("position",Position,"stage_src")].MatchesNative(null)&&
                baseline.Cells[("position",Position,"qty")].MatchesNative((double)Full)&&
                Convert.ToBoolean(baseline.Cells[("contract",Document,"locked")].Value),"exact native opening candidate changed");
            scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-ks-volume-"+Guid.NewGuid().ToString("N")));Directory.CreateDirectory(scratch);
            EstimateUiSettings.CheckProfileDirectory=scratch;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();var view=new ActsEditorView();var statuses=new List<string>();
            view.StatusRequested+=(_,message)=>statuses.Add(message);
            host=new Window{Content=view,Width=1250,Height=820,ShowActivated=false,ShowInTaskbar=false};host.Show();view.ShowActSelector(true);
            var bind=view.BindOwnedSchema32EditableAsync(cs,lease.Nonce,Document,doc.Title,Act,lease.Cursor,Agreement);
            Program.PumpUntil(()=>bind.IsCompleted,"open exact unsigned KS");bind.GetAwaiter().GetResult();
            var session=(Guid)M(view,"_scopedSession")!;var grid=(DataGrid)view.FindName("ActGrid");
            bool Ready()=>view.SelectedActId==Act&&M(view,"ScopedCanSubmit") is true&&!view.HasCacheActivity&&M(view,"_scopedPending") is null&&M(view,"_scopedInputs") is not null;
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo)=>
                ((IEnumerable)M(view,undo?"_scopedUndo":"_scopedRedo")!).Cast<object>().Select(h=>((SqlWritePreparedCommand)M(h,"Command")!,(SqlWriteExecutionResult)M(h,"Result")!)).ToArray();
            Program.PumpUntil(()=>view.SelectedActId==Act&&view.ScopedReadCursor is {IsPartial:false}&&
                M(view,"_sheet") is SqlServerActs.ActSheetData&&!view.HasCacheActivity&&M(view,"_scopedPending") is null,
                "complete native KS opening");
            Need(History(true).Length==0&&History(false).Length==0&&view.ScopedReadCursor!.IsSameCompletedCheckpoint(baseline.Cursor),"fresh history/owner differs");
            var sheet=M(view,"_sheet") as SqlServerActs.ActSheetData;var source=sheet?.Positions.Single(p=>p.PositionId==Position);
            Need(sheet is not null&&sheet.Form==Form&&sheet.NativeOwner==(Document,Act)&&sheet.Positions.Count==PositionCount&&source is {OutOfKp:false,LineFormula:"",SystemId:SystemId}&&source.LineQty==Before&&
                source.QtyByKp-source.ClosedByOthers==Full&&source.LineId==Line,"actual sheet candidate/full remaining differs");
            var originals=M(M(view,"_scopedInputs"),"Quantities") as IDictionary;
            bool selectedAdmitted=originals?.Contains(Position)==true;
            var title=(TextBlock)view.FindName("TotalValue");Need(title.Text==Money.Format(baseline.Act.Total),"visible unsigned act total differs");
            var close=(Button)view.FindName("CloseVolumesButton");
            // A special form or legal owner can legitimately deny this action.
            // Do not wait for readiness that the native admission cannot grant.
            Console.WriteLine($"FINAL_KS_VOLUME_ADMISSION editable={M(view,"_scopedEditable")} can_submit={M(view,"ScopedCanSubmit")} locked={M(view,"_contractLocked")} count={originals?.Count??0} selected={selectedAdmitted} close_enabled={close.IsEnabled}");
            int Refused(string reason)
            {
                var save=(Button)view.FindName("SaveButton");var export=CostTabToolbarChecks.OpenMenu(save,()=>Click(save));
                Need(new[]{"ExportActMenuItem","VorMenuItem","ExportAllMenuItem"}.All(name=>
                    export.Items.OfType<MenuItem>().Single(i=>i.Name==name) is {IsEnabled:true,Tag:not null}),"native read-only export controls differ");
                export.IsOpen=false;
                VerifyRaw(baseline,Read(cs,lease.Nonce),Before,0);Need(!File.Exists(marker),"refused scenario created mutation marker");
                Console.WriteLine($"FINAL_KS_VOLUME_REFUSED reason={reason} export_controls=3 journal=0 raw_graph_unchanged=True");return 2;
            }
            if(!close.IsEnabled)return Refused("native close toolbar disabled");
            // No selection must not silently fill/clear all rows.
            if(grid.SelectionUnit==DataGridSelectionUnit.FullRow)grid.UnselectAll();else grid.SelectedCells.Clear();
            Need(GridSelectionScope.Rows(grid).Length==0,"cannot establish exact empty selection");
            var menu=CostTabToolbarChecks.OpenMenu(close,()=>Click(close));
            var emptyFill=menu.Items.OfType<MenuItem>().Single(i=>i.Name=="FillRestButton");var emptyClear=menu.Items.OfType<MenuItem>().Single(i=>i.Name=="ClearButton");
            Need(!emptyFill.IsEnabled&&!emptyClear.IsEnabled,"empty selection admits quantity mutation");menu.IsOpen=false;
            VerifyRaw(baseline,Read(cs,lease.Nonce),Before,0);
            var column=grid.Columns.Single(c=>Equals(c.Header,"В этом акте"));
            var row=grid.Items.OfType<KsRowVm>().Single(r=>!r.IsSection&&r.PositionId==Position);
            grid.ScrollIntoView(row,column);grid.UpdateLayout();Program.PumpUntil(()=>grid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow,"real selected quantity row");
            grid.CurrentCell=new(row,column);
            bool selected=grid.SelectionUnit==DataGridSelectionUnit.FullRow?GridSelectionScope.SelectSingleRow(grid,row):GridSelectionScope.SelectSingleCell(grid,new(row,column));
            Need(selected&&GridSelectionScope.Rows(grid).SequenceEqual(new object[]{row}),"cannot select exact one native row");
            menu=CostTabToolbarChecks.OpenMenu(close,()=>Click(close));
            var fill=menu.Items.OfType<MenuItem>().Single(i=>i.Name=="FillRestButton");var clear=menu.Items.OfType<MenuItem>().Single(i=>i.Name=="ClearButton");
            if(!fill.IsEnabled)
            {
                menu.IsOpen=false;return Refused($"native selected fill disabled; admitted={selectedAdmitted}; clear={clear.IsEnabled}");
            }
            Need(selectedAdmitted&&clear.IsEnabled&&fill.Tag is not null&&Ready(),"selected real close/clear owner or admission disagrees");
            Console.WriteLine($"FINAL_KS_VOLUME_MENU doc={Document} act={Act} position={Position} line={Line} before={Before} close_to={Full} empty_refused=True clear_admitted=True journal=0");
            using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(file,new{Database,DatabaseGuid,Deployment,Epoch,Document,Act,Position,Line,StartedUtc=DateTime.UtcNow});
            var seenOps=new HashSet<Guid>();
            void Settle(bool undoSide,decimal expected,long journal)
            {
                Program.PumpUntil(()=>Ready()&&History(undoSide).Length==1&&History(!undoSide).Length==0,"actual KS quantity + own history readback");
                var step=History(undoSide).Single();Need(step.Command.Adapter is SqlActQuantityCommand&&seenOps.Add(step.Command.Intent.OperationId)&&
                    SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result),"actual typed own history receipt missing");
                var receipt=SqlWriteReceipt.RequireConfirmed(session,step.Command.Intent,step.Result);
                var changed=receipt.Changes.Where(c=>!c.Before.Equals(c.After)).ToArray();
                Need(changed is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Act,Act,$"position_{Position}_qty")&&
                    change.Before.MatchesNative((double)(expected==Before?Full:Before))&&change.After.MatchesNative((double)expected),"actual receipt changed another native target");
                var read=Read(cs,lease.Nonce,step,session);VerifyRaw(baseline,read,expected,journal);
                var shown=view.ActsSnapshot.Single(a=>a.Id==Act&&a.ContractId==Document);
                var mounted=grid.Items.OfType<KsRowVm>().Single(r=>!r.IsSection&&r.PositionId==Position);
                Need(shown.Total==read.Act.Total&&shown.Materials==read.Act.Materials&&mounted.NowValue==expected&&
                    ((TextBlock)view.FindName("TotalValue")).Text==Money.Format(read.Act.Total)&&view.ScopedReadCursor!.IsSameCompletedCheckpoint(read.Cursor),"actual row/totals publication differs from native");
                if(expected==Before)Need(read.Act.Total==baseline.Act.Total&&read.Act.Materials==baseline.Act.Materials,"own Undo did not restore act money");
                Console.WriteLine($"FINAL_KS_VOLUME_RECEIPT op={step.Command.Intent.OperationId} qty={expected} total={read.Act.Total} journal={journal} native_cells={read.Cells.Count} exact=True");
            }
            // A native warning can only stop this exact private test, never a retry.
            var watchdog=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};var elapsed=Stopwatch.StartNew();
            watchdog.Tick+=(_,_)=>{if(elapsed.Elapsed>TimeSpan.FromSeconds(100)){Console.Error.WriteLine("KS action unresolved; stop own process; fixture consumed; no replay.");Environment.Exit(3);}};
            watchdog.Start();try{Click(fill);Settle(true,Full,1);var inverse=view.ApplyScopedHistoryAsync(false);
                Program.PumpUntil(()=>inverse.IsCompleted,"own KS Undo command");inverse.GetAwaiter().GetResult();Settle(false,Before,2);}finally{watchdog.Stop();}
            Console.WriteLine("FINAL_KS_VOLUME_ACTUAL_PASS actual_menu=1 no_selection_guard=True own_Undo_command=1 journal=2 raw_graph_restored=True");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{host?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
