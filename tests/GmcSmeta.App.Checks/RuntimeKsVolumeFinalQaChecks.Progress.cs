using System.Data;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static partial class RuntimeKsVolumeFinalQaChecks
{
    // Real progress surface and Cancel; the existing renderer is verified
    // separately so this check does not launch a default Excel viewer.
    internal static int RunProgress(string manifestPath)
    {
        Application? app=null;Window? host=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact reviewed disposable progress copy only");
            string marker=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,"finalQAKsVolume-attempt.json");
            Need(!File.Exists(marker),"consumed mutation fixture");
            var target=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);
            Need(doc.ObjectId==ObjectId&&doc.CompanyId==Company&&doc.Kind==Kind&&doc.Positions==PositionCount&&doc.LegalIdentity?.AgreementId==Agreement,
                "exact native progress owner differs");
            var baseline=Read(cs,lease.Nonce);Need(baseline.Journal==0&&baseline.Lines==LineCount&&baseline.Cells[("line",Line,"qty")].MatchesNative((double)Before),"native baseline not pristine");
            string scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-ks-progress-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(scratch);EstimateUiSettings.CheckProfileDirectory=scratch;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();var workspace=new ContractActsWorkspace();
            host=new Window{Content=workspace,Width=1250,Height=820,ShowInTaskbar=false};host.Show();host.Activate();
            var binding=new ContractActsWorkspace.ProgressExportBinding(doc,doc.Title,lease.Cursor);
            workspace.BindOwnedKs2(cs,lease.Nonce,Document,doc.Title,lease.Cursor,()=>binding);
            var editor=(ActsEditorView)workspace.FindName("EmbeddedEditor");
            Program.PumpUntil(()=>host.IsActive&&editor.CanNavigateWorkspace&&editor.ScopedReadCursor is {IsPartial:false}&&
                M(workspace,"_allActs") is AllContractActsWindow overview&&!overview.IsBusy,"actual native KS workspace ready");
            var progress=(RadioButton)workspace.FindName("ProgressMode");Need(progress.IsEnabled&&progress.IsVisible,"actual progress switch unavailable");
            ((ISelectionItemProvider)new RadioButtonAutomationPeer(progress).GetPattern(PatternInterface.SelectionItem)!).Select();
            var grid=(DataGrid)workspace.FindName("SummaryGrid");
            Program.PumpUntil(()=>grid.IsVisible&&M(workspace,"_summaryCancellation") is null&&M(workspace,"_ownedProgressCursor") is SqlWriteFeedCursor {IsPartial:false}&&
                M(workspace,"_summary") is SqlServerActs.SummaryData&&M(workspace,"_totals") is ContractTotals,"actual native progress publication");
            var summary=(SqlServerActs.SummaryData)M(workspace,"_summary")!;var totals=(ContractTotals)M(workspace,"_totals")!;
            var cursor=(SqlWriteFeedCursor)M(workspace,"_ownedProgressCursor")!;
            var ordered=SqlKsProgressExportProjection.InWorkbookOrder(summary.Acts);
            Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&summary.Positions.Count==PositionCount&&ordered.Select(a=>a.Id).Order().SequenceEqual(new long[]{1,3,5,6,10054}),"native progress snapshot differs");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
                var fresh=SqlKsProgressExportProjection.Read(conn,tx,Document,default);
                Need(SqlKSProgressInputs(doc,totals,summary,ordered,fresh),"displayed progress differs from independent native projection");
                tx.Commit();
            }
            var rest=(CheckBox)workspace.FindName("SummaryRestOnly");var byAct=(ToggleButton)workspace.FindName("SummaryByActToggle");
            void Toggle(ToggleButton control,bool value)
            {
                Need(control.IsEnabled&&control.IsVisible,"actual toggle unavailable "+control.Name);
                if(control.IsChecked!=value)((IToggleProvider)new ToggleButtonAutomationPeer(control).GetPattern(PatternInterface.Toggle)!).Toggle();
                Need(control.IsChecked==value,"actual toggle did not change "+control.Name);
            }
            KsSummaryVm[] Rows()=>grid.Items.OfType<KsSummaryVm>().Where(r=>!r.IsTop&&!r.IsSub&&r.PositionId>0).ToArray();
            var byId=summary.Positions.ToDictionary(p=>p.PositionId);
            Toggle(rest,false);var all=Rows();Need(all.Length==PositionCount&&all.All(r=>byId.TryGetValue(r.PositionId,out var p)&&r.LeftRaw==p.Left&&r.LeftSumRaw==p.LeftSum&&r.PriceRaw==p.Price&&
                r.PerAct.OrderBy(v=>v.Key).SequenceEqual(p.PerAct.OrderBy(v=>v.Key))),"all actual displayed position fields differ");
            Toggle(rest,true);var remaining=Rows();var expect=all.Where(r=>Math.Abs(byId[r.PositionId].Left)>0.000001m).ToArray();
            Need(expect.Length>0&&expect.Length<all.Length&&remaining.SequenceEqual(expect,ReferenceEqualityComparer.Instance),"real remainder filter changed wrong rows");
            Toggle(rest,false);Need(Rows().SequenceEqual(all,ReferenceEqualityComparer.Instance),"real filter did not restore original rows");
            DataGridColumn[] ActColumns()=>grid.Columns.Where(c=>TableColumnMenu.GetStableId(c).StartsWith("act-",StringComparison.Ordinal)).ToArray();
            Need(ActColumns().Length==5&&ActColumns().Select(c=>TableColumnMenu.GetStableId(c)).SequenceEqual(ordered.Select(a=>"act-"+a.Id)),"actual act columns differ");
            Toggle(byAct,true);Need(ActColumns().All(c=>c.Visibility==Visibility.Visible),"real detail mode did not display all five act columns");
            Toggle(byAct,false);Need(ActColumns().All(c=>c.Visibility!=Visibility.Visible),"real compact mode did not hide five act columns");
            Toggle(rest,true);var row=remaining.First(r=>r.LeftSumRaw!=0m);var column=grid.Columns.Single(c=>Equals(c.Header,"Σ Остаток, ₽"));
            grid.ScrollIntoView(row,column);grid.UpdateLayout();Program.PumpUntil(()=>grid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow,"real remainder row");
            Need(GridSelectionScope.SelectSingleCell(grid,new(row,column)),"actual remainder cell selection failed");
            var selected=(TextBlock)workspace.FindName("SummarySelectionTotal");
            Program.PumpUntil(()=>selected.IsVisible&&selected.Text==$"Σ выделено: {Money.Format(byId[row.PositionId].LeftSum)} ₽","actual selected remainder total");
            var export=(Button)workspace.FindName("SummaryExportButton");byte[] sentinel=[7,2,1,6];string canceled=Path.Combine(scratch,"cancel.xlsx");File.WriteAllBytes(canceled,sentinel);
            RuntimeKsFinalQaChecks.CancelExactOwnedPicker(host,"Сохранить в Excel",canceled,()=>Click(export),()=>M(workspace,"_summaryExportCancellation") is null&&export.IsEnabled);
            Need(File.ReadAllBytes(canceled).SequenceEqual(sentinel)&&Rows().SequenceEqual(remaining,ReferenceEqualityComparer.Instance),"actual Cancel changed output or selection projection");
            Console.WriteLine($"FINAL_KS_PROGRESS_UI rows={all.Length} remaining={remaining.Length} fully_closed={all.Length-remaining.Length} acts={ordered.Length} selected_id={row.PositionId} selected_sum={row.LeftSumRaw} actual_cancel=True");
            // No actual save button completion claimed: this exact accepted snapshot
            // is rendered through the existing workbook and actual verifier, then reopened.
            string path=Path.Combine(scratch,"verified-renderer.xlsx");int issues=-1;
            ExportFilePublication.Write(path,stream=>{using var book=KsProgressWorkbook.Create(summary,totals,ordered,doc.Title,DateTime.Today);
                issues=KsProgressExcelVerification.SaveAndVerify(book,stream,summary,totals,ordered,default);});
            using var saved=new XLWorkbook(path);var sheet=saved.Worksheet(1);int seen=0,index=KsProgressWorkbook.FirstDataRow,offset=7+ordered.Length;
            Need(sheet.Cell(3,1).GetString()==KsProgressWorkbook.ProgressCaption(totals,ordered)&&
                ordered.Select((a,i)=>sheet.Cell(KsProgressWorkbook.HeaderRow,7+i).GetString()=="КС № "+a.Number).All(x=>x),"renderer act headings or total caption differ");
            bool Numeric(IXLCell cell,decimal expected,int precision)=>cell.Value.IsNumber&&decimal.Round((decimal)cell.GetDouble(),precision,MidpointRounding.AwayFromZero)==decimal.Round(expected,precision,MidpointRounding.AwayFromZero);
            int mismatches=0;
            foreach(var (_,section,positions) in KsWorkspaceProjection.ExportSummaryGroups(summary))
            {
                index++;
                if(section)continue;
                foreach(var p in positions)
                {
                    if(sheet.Cell(index,2).GetString()!=p.Name||sheet.Cell(index,3).GetString()!=p.Unit||!Numeric(sheet.Cell(index,4),p.QtyByKp,6)||!Numeric(sheet.Cell(index,5),p.Price,6)||
                        !Numeric(sheet.Cell(index,offset),p.Done,6)||!Numeric(sheet.Cell(index,offset+1),p.DoneSum,2)||!Numeric(sheet.Cell(index,offset+2),p.Left,6)||!Numeric(sheet.Cell(index,offset+3),p.LeftSum,2)||
                        ordered.Select((a,i)=>(cell:sheet.Cell(index,7+i),qty:p.PerAct.GetValueOrDefault(a.Id))).Any(v=>v.qty==0m?!v.cell.IsEmpty():!Numeric(v.cell,v.qty,6)))mismatches++;
                    index++;seen++;
                }
            }
            Need(seen==PositionCount&&sheet.Cell(index,2).GetString()=="ИТОГО материалы","renderer truncated filter-hidden positions or changed footer");
            if(issues>0&&saved.Worksheets.TryGetWorksheet("Контроль",out var control))
                for(int r=3;r<=Math.Min(6,control.LastRowUsed()!.RowNumber());r++)Console.WriteLine($"FINAL_KS_PROGRESS_CONTROL address={control.Cell(r,1).GetString()} expected={control.Cell(r,3).GetString()} actual={control.Cell(r,4).GetString()}");
            VerifyRaw(baseline,Read(cs,lease.Nonce),Before,0);Need(!File.Exists(marker),"read-only progress created mutation marker");
            Console.WriteLine($"FINAL_KS_PROGRESS_RENDERER rows={seen} acts={ordered.Length} issues={issues} row_mismatches={mismatches} sheets={saved.Worksheets.Count} journal=0 raw_graph_unchanged=True actual_save=False");
            Need(issues==0&&mismatches==0&&saved.Worksheets.Count==1,"actual native renderer reopened with control discrepancy");
            Console.WriteLine("FINAL_KS_PROGRESS_ACTUAL_PASS actual_controls=4 actual_picker_cancel=1 separate_renderer_reopened=True actual_save=False journal=0");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{host?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }

    private static bool SqlKSProgressInputs(DocRow owner,ContractTotals totals,SqlServerActs.SummaryData summary,
        IReadOnlyList<SqlServerActs.ActInfo> acts,SqlKsProgressExportProjection.Snapshot fresh)=>
        SqlKsProgressExportProjection.SameWorkbookInputs(owner,totals,summary,acts,fresh,default);
}
