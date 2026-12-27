using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using PdfSharp.Pdf.IO;

// Read-only final QA on the single explicitly restored and installed A catalog.
// Native Windows picker automation is confined to this test's exact owned dialog.
internal static class RuntimeKsFinalQaChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private const string Deployment="f760f0006bf9444e812ea1c1b722ccd9";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41");
    private static readonly Guid Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic;
    private static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("FINAL_KS_QA: "+message);}
    private static object? Member(object o,string name)=>o.GetType().GetField(name,Members)?.GetValue(o)??o.GetType().GetProperty(name,Members)?.GetValue(o);
    private static T Await<T>(Task<T> task,string label){Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static void Click(Button button)
    {
        Need(button.IsVisible&&button.IsEnabled,"actual button inaccessible "+button.Name);
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
    }

    internal static int Run(string manifestPath,string documentText,string actText)
    {
        Application? app=null;Window? host=null;string? scratch=null;
        try
        {
            int document=int.Parse(documentText,CultureInfo.InvariantCulture);
            long actId=long.Parse(actText,CultureInfo.InvariantCulture);
            Need(document==10&&actId==1,"exact reviewed signed doc10/act1 inventory required");
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
            var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact isolated FinalQA A manifest only");
            var target=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.SingleOrDefault(d=>d.Id==document) is {ObjectId:7,CompanyId:2,Kind:"main",Locked:true,Positions:949,BaseContractId:null,StageRest:false},"exact reviewed signed document not admitted");
            long Journal()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
                return Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
            }
            var journal=Journal();Need(journal==0,"read-only A journal was not pristine; stop rather than reuse unknown state");
            scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-ks-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(scratch);
            Console.WriteLine("FINAL_KS_QA_SCRATCH="+scratch);
            app=Program.CreateApplication();
            var view=new ActsEditorView();
            var statuses=new List<string>();view.StatusRequested+=(_,message)=>statuses.Add(message);
            host=new Window{Content=view,Width=1100,Height=730,ShowActivated=false,ShowInTaskbar=false};
            host.Show();view.ShowActSelector(true);
            var bind=view.BindOwnedSchema32ReadOnlyAsync(cs,lease.Nonce,document,"FinalQA signed KS",actId);
            Program.PumpUntil(()=>bind.IsCompleted,"open exact signed KS");bind.GetAwaiter().GetResult();
            var cursor=view.ScopedReadCursor;
            var grid=(DataGrid)view.FindName("ActGrid");
            var selected=view.ActsSnapshot.Single(a=>a.Id==actId&&a.ContractId==document);
            var sheet=Member(view,"_sheet") as SqlServerActs.ActSheetData;
            var details=Member(view,"_details") as SqlServerActs.ActDetails;
            var signedCheck=(CheckBox)view.FindName("SignedCheck");var pnr=(TextBox)view.FindName("PnrInput");
            Console.WriteLine($"FINAL_KS_SIGNED_GUARDS selected={view.SelectedActId} native_act={selected.Id}/{selected.ContractId} signed={selected.Signed} lines={selected.Lines} vat={selected.VatRate} override={selected.DiscountOverride} manual={selected.ManualTotalCents} details_signed={details?.Signed} details_lock={details?.ContractLocked} sheet_owner={sheet?.NativeOwner} roots={sheet?.Positions.Count} form={sheet?.Form} cursor={cursor is not null} cursor_partial={cursor?.IsPartial} epoch={cursor?.ProtocolEpoch} host_locked={Member(view,"_contractLocked")} grid_readonly={grid.IsReadOnly} scoped_editable={Member(view,"_scopedEditable")} scoped_inputs={Member(view,"_scopedInputs") is not null} signed_checked={signedCheck.IsChecked} signed_enabled={signedCheck.IsEnabled} pnr_enabled={pnr.IsEnabled} can_create={view.CanCreateAct}");
            Need(selected is {Signed:true,Lines:192,VatRate:22m,DiscountOverride:false,ManualTotalCents:-1},"signed native header differs");
            Need(details is {Signed:true}&&sheet is {Positions.Count:949,Form:"dns"}&&sheet.NativeOwner==(document,actId),"signed native sheet/owner differs");
            Need(cursor is {IsPartial:false}&&cursor.ProtocolEpoch==Epoch&&view.SelectedActId==actId,"signed displayed checkpoint/act differs");
            Need(Member(view,"_contractLocked") is true&&Member(view,"_scopedEditable") is false&&Member(view,"_scopedInputs") is null&&
                signedCheck is {IsChecked:true,IsEnabled:false}&&!pnr.IsEnabled&&!view.CanCreateAct,"signed read-only ownership or visible control guards differ");
            // Actual editor admission is authoritative: a WPF DataGrid's IsReadOnly property alone
            // is not the scoped BeginningEdit guard. Never commit an attempted signed edit.
            var editRow=grid.Items.OfType<KsRowVm>().First(r=>!r.IsSection&&r.NowValue>0m);
            var qtyColumn=grid.Columns.Single(c=>Equals(c.Header,"В этом акте"));
            grid.ScrollIntoView(editRow,qtyColumn);grid.UpdateLayout();
            Program.PumpUntil(()=>grid.ItemContainerGenerator.ContainerFromItem(editRow) is DataGridRow,"real signed quantity row");
            grid.CurrentCell=new DataGridCellInfo(editRow,qtyColumn);
            if(grid.SelectionUnit==DataGridSelectionUnit.Cell)
            {grid.SelectedCells.Clear();grid.SelectedCells.Add(grid.CurrentCell);}
            else grid.SelectedItem=editRow;
            grid.Focus();
            Need(ReferenceEquals(grid.CurrentCell.Item,editRow)&&ReferenceEquals(grid.CurrentCell.Column,qtyColumn),"signed quantity test did not select exact physical cell");
            var began=grid.BeginEdit();var editor=GridEditInteraction.EditingCellContent(grid);
            if(began||editor is not null){grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
            Console.WriteLine($"FINAL_KS_SIGNED_BEGIN_EDIT position={editRow.PositionId} old={editRow.NowValue} grid_readonly={grid.IsReadOnly} began={began} editor={editor is not null}");
            Need(!began&&editor is null&&Journal()==journal,"actual signed quantity editor opened or journal changed");
            Need(view.ActsSnapshot.OrderBy(a=>a.Id).Select(a=>(a.Id,a.Signed,a.Lines)).SequenceEqual(
                new (long,bool,int)[]{(1,true,192),(3,true,119),(5,true,24),(6,false,547),(10054,false,147)}),"exact native act inventory differs");
            var total=(TextBlock)view.FindName("TotalValue");Need(total.Text==Money.Format(selected.Total),"visible signed act total differs");
            var save=(Button)view.FindName("SaveButton");
            ContextMenu Menu(Button button)=>CostTabToolbarChecks.OpenMenu(button,()=>Click(button));
            var exportMenu=Menu(save);
            foreach(var name in new[]{"ExportActMenuItem","VorMenuItem","ExportAllMenuItem"})
                Need(exportMenu.Items.OfType<MenuItem>().Single(i=>i.Name==name) is {IsEnabled:true,Tag:not null},"signed read-only export command unavailable "+name);
            exportMenu.IsOpen=false;
            var more=Menu((Button)view.FindName("MoreButton"));
            Need(!more.Items.OfType<MenuItem>().Single(i=>i.Name=="DeleteActMenuItem").IsEnabled&&
                !more.Items.OfType<MenuItem>().Single(i=>i.Name=="ExtraMenuItem").IsEnabled,"signed writes admitted");more.IsOpen=false;
            Console.WriteLine($"FINAL_KS_SIGNED_MENU doc={document} act={actId} roots={sheet!.Positions.Count} acts={view.ActsSnapshot.Count} total={selected.Total} read_only=True tagged_exports=3 journal={journal}");

            // Independent accepted native print package using the actual displayed owner proof.
            var captured=typeof(ActsEditorView).GetMethod("CaptureScopedReadTarget",Members)!.Invoke(view,null);
            Need(captured is not null,"displayed export target missing");
            SqlServerKsPrintData.EditorExportReadCheck Proof(SqlServerKsPrintData.EditorExport route)=>
                (SqlServerKsPrintData.EditorExportReadCheck)typeof(ActsEditorView).GetMethod("CaptureEditorExportProof",Members)!.Invoke(view,[captured,route])!;
            var customer=Await(SqlServerKsPrintData.ReadOwnedActAsync(cs,lease.Nonce,cursor!,document,actId,selected.Number,selected.Date,false,
                requiredEditorDisplay:Proof(SqlServerKsPrintData.EditorExport.Customer)),"read native customer package");
            var vor=Await(SqlServerKsPrintData.ReadOwnedActAsync(cs,lease.Nonce,cursor!,document,actId,selected.Number,selected.Date,true,
                requiredEditorDisplay:Proof(SqlServerKsPrintData.EditorExport.Vor)),"read native VOR package");
            var all=Await(SqlServerKsPrintData.ReadOwnedAllAsync(cs,lease.Nonce,cursor!,document,actId,selected.Number,selected.Date,
                requiredEditorDisplay:Proof(SqlServerKsPrintData.EditorExport.All)),"read native all-act packages");
            bool SameAct(SqlServerActs.ActInfo a)=>a.Id==selected.Id&&a.ContractId==selected.ContractId&&a.Number==selected.Number&&
                a.Date==selected.Date&&a.Signed==selected.Signed&&a.Lines==selected.Lines&&a.Total==selected.Total&&a.Ks3Net==selected.Ks3Net&&a.Vat==selected.Vat&&
                a.Materials==selected.Materials&&a.Smr==selected.Smr&&a.Transport==selected.Transport&&a.Pnr==selected.Pnr;
            Need(customer.Scope.LegalAgreementId==4&&vor.Scope.LegalAgreementId==4&&all.All(p=>p.Scope.LegalAgreementId==4)&&
                customer.Report.Acts.Any(SameAct)&&SameAct(vor.Report.Acts.Single())&&all.Any(p=>p.Report.Acts.Any(SameAct))&&
                all.SelectMany(p=>p.Report.Acts).Where(a=>a.ContractId==document).Select(a=>a.Id).Distinct().Order().SequenceEqual(new long[]{1,3,5,6,10054}),
                "native print package owner/act or explicit legal agreement differs");
            var form=KsCustomerForms.Resolve(customer);
            Need(form!=KsCustomerForms.Form.Dneprovsky,"original external template unavailable; no substitution");
            Console.WriteLine($"FINAL_KS_NATIVE_PACKAGE form={form} customer_acts={customer.Report.Acts.Count} vor_positive={vor.LinesFor(actId).Count(l=>l.Quantity>0)} all_reports={all.Count} missing_requisites={KsExportRequisitesAudit.Missing(customer).Count}");

            // A separately labelled fallback uses accepted native data and the production final proof.
            // Its successful publication is not evidence that a physical Save dialog completed.
            string Native(string name,SqlServerKsPrintData.EditorExport route,IReadOnlyList<SqlServerKsPrintData.Package> packages,Action<Stream> render)
            {
                string path=Path.Combine(scratch!,name);
                using var prepared=Await(Task.Run(()=>ExportFilePublication.Stage(path,render)),"stage native fallback "+name);
                var first=packages[0];
                var proof=Await(SqlServerKsPrintData.ProveOwnedEditorExportAsync(cs,lease.Nonce,document,actId,selected.Number,selected.Date,
                    route,packages,first.ReadCursor,first.ReadKinds,default),"prove native fallback "+name);
                Need(proof.IsCompletedContinuationOf(cursor!),"native fallback proof no longer current");
                prepared.Publish();return path;
            }
            void SaveWorkbook(Stream stream,Func<XLWorkbook> create){using var book=create();book.SaveAs(stream);}
            var fallbackXlsx=Native("native-customer.xlsx",SqlServerKsPrintData.EditorExport.Customer,[customer],stream=>SaveWorkbook(stream,()=>KsCustomerForms.Create(customer)));
            CheckKsWorkbook(fallbackXlsx,[customer]);
            var fallbackPdf=Native("native-customer.pdf",SqlServerKsPrintData.EditorExport.Customer,[customer],stream=>stream.Write(KsPdfForms.Create(customer)));
            var pdfPages=CheckPdf(fallbackPdf,customer);
            var fallbackVor=Native("native-vor.xlsx",SqlServerKsPrintData.EditorExport.Vor,[vor],stream=>SaveWorkbook(stream,()=>KsVorForms.Create(vor,actId)));
            var vorRows=CheckVor(fallbackVor,vor,actId);
            var fallbackAll=Native("native-all.xlsx",SqlServerKsPrintData.EditorExport.All,all,stream=>SaveWorkbook(stream,()=>KsCustomerForms.CreateAll(all)));
            CheckKsWorkbook(fallbackAll,all);
            Need(Journal()==journal,"native fallback changed journal");
            Console.WriteLine($"FINAL_KS_NATIVE_FALLBACK_PASS customer_gross={customer.Report.PeriodGross} pdf_pages={pdfPages} vor_rows={vorRows} all_reports={all.Count} journal_unchanged=True");

            // Real user handlers: no reflection into a writer or bypass of the modal selection.
            string cancelPath=Path.Combine(scratch,"cancel.pdf");byte[] sentinel=[7,11,23];File.WriteAllBytes(cancelPath,sentinel);
            RunPicker(host,view,save,statuses,"ExportActMenuItem","Сохранить КС-2 и КС-3",cancelPath,cancel:true);
            Need(File.ReadAllBytes(cancelPath).SequenceEqual(sentinel)&&Journal()==journal,"actual Cancel changed old file or journal");
            Console.WriteLine("FINAL_KS_ACTUAL_CANCEL_PASS existing_bytes_unchanged=True journal_unchanged=True");
            string actualXlsx=Path.Combine(scratch,"actual-customer.xlsx");
            RunPicker(host,view,save,statuses,"ExportActMenuItem","Сохранить КС-2 и КС-3",actualXlsx);
            CheckKsWorkbook(actualXlsx,[customer]);
            string actualPdf=Path.Combine(scratch,"actual-customer.pdf");
            RunPicker(host,view,save,statuses,"ExportActMenuItem","Сохранить КС-2 и КС-3",actualPdf);
            Need(CheckPdf(actualPdf,customer)==pdfPages,"actual PDF page count differs from accepted native render");
            string actualVor=Path.Combine(scratch,"actual-vor.xlsx");
            RunPicker(host,view,save,statuses,"VorMenuItem","Ведомость объёмов работ",actualVor);
            Need(CheckVor(actualVor,vor,actId)==vorRows,"actual VOR rows differ from accepted native render");
            string actualAll=Path.Combine(scratch,"actual-all.xlsx");
            RunPicker(host,view,save,statuses,"ExportAllMenuItem","Все акты в Excel",actualAll);
            CheckKsWorkbook(actualAll,all);
            Need(Journal()==journal&&view.SelectedActId==actId&&((CheckBox)view.FindName("SignedCheck")).IsChecked==true&&
                Member(view,"_scopedEditable") is false&&Member(view,"_scopedInputs") is null&&!Directory.EnumerateFiles(scratch,".gmc-export-*").Any(),"output mutated signed owner/journal or left staging");
            Console.WriteLine($"FINAL_KS_ACTUAL_PASS doc={document} act={actId} actual_menu=4 actual_picker_cancel=1 customer_gross={customer.Report.PeriodGross} pdf_pages={pdfPages} vor_rows={vorRows} all_reports={all.Count} exact_signed=True journal_unchanged=True");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            host?.Close();app?.Shutdown();
            if(scratch is not null&&Directory.Exists(scratch))
            {
                foreach(var file in Directory.EnumerateFiles(scratch))
                {
                    Need(Path.GetDirectoryName(Path.GetFullPath(file))==scratch,"unexpected outside scratch path");File.Delete(file);
                }
                Directory.Delete(scratch);
            }
        }
    }

    // Distinct exact legal R4 fixture. The DNS doc10/act1 path above is unchanged.
    internal static int RunR4(string manifestPath,string documentText,string actText)
    {
        Application? app=null;Window? host=null;string? scratch=null;
        try
        {
            int document=int.Parse(documentText,CultureInfo.InvariantCulture);
            long actId=long.Parse(actText,CultureInfo.InvariantCulture);
            Need(document==33&&actId==31,"exact reviewed R4 doc33/act31 only");
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
            var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact isolated FinalQA A manifest only");
            var target=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var nativeDoc=lease.Documents.SingleOrDefault(d=>d.Id==document);
            Need(nativeDoc is {ObjectId:11,CompanyId:2,Kind:"dop",Locked:false,StageRest:false},"exact reviewed R4 agreement addendum not admitted");
            long Journal()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
                return Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
            }
            var journal=Journal();Need(journal==0,"read-only A journal was not pristine");
            scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-r4-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(scratch);
            app=Program.CreateApplication();var view=new ActsEditorView();
            var statuses=new List<string>();view.StatusRequested+=(_,message)=>statuses.Add(message);
            host=new Window{Content=view,Width=1100,Height=730,ShowActivated=false,ShowInTaskbar=false};host.Show();view.ShowActSelector(true);
            var bind=view.BindOwnedSchema32ReadOnlyAsync(cs,lease.Nonce,document,"FinalQA signed R4",actId);
            Program.PumpUntil(()=>bind.IsCompleted,"open exact signed R4");bind.GetAwaiter().GetResult();
            var cursor=view.ScopedReadCursor;var selected=view.ActsSnapshot.Single(a=>a.Id==actId&&a.ContractId==document);
            var sheet=Member(view,"_sheet") as SqlServerActs.ActSheetData;var details=Member(view,"_details") as SqlServerActs.ActDetails;
            var signedCheck=(CheckBox)view.FindName("SignedCheck");var grid=(DataGrid)view.FindName("ActGrid");
            Console.WriteLine($"FINAL_R4_SIGNED_GUARDS doc={document} act={actId} roots={sheet?.Positions.Count} lease_positions={nativeDoc?.Positions} owner={sheet?.NativeOwner} form={sheet?.Form} signed={selected.Signed} lines={selected.Lines} round_rows={selected.RoundRows} rows_exact={selected.RowsExact} host_locked={Member(view,"_contractLocked")} scoped_editable={Member(view,"_scopedEditable")} details_signed={details?.Signed} total={selected.Total}");
            Need(selected is {Signed:true,Lines:38,RoundRows:true,RowsExact:false}&&details is {Signed:true}&&
                sheet is not null&&sheet.Form.Trim().Equals("r4",StringComparison.OrdinalIgnoreCase)&&sheet.Positions.Count>=38&&sheet.NativeOwner==(document,actId),"exact native R4 signed act/sheet differs");
            Need(view.ActsSnapshot.Where(a=>a.Signed).OrderBy(a=>a.Id).Select(a=>(a.Id,a.Lines)).SequenceEqual(
                new (long,int)[]{(26,12),(27,13),(28,10),(29,8),(30,8),(31,38)}),"exact reviewed signed R4 inventory changed");
            Need(cursor is {IsPartial:false}&&cursor.ProtocolEpoch==Epoch&&view.SelectedActId==actId&&
                Member(view,"_contractLocked") is true&&Member(view,"_scopedEditable") is false&&Member(view,"_scopedInputs") is null&&
                signedCheck is {IsChecked:true,IsEnabled:false}&&!view.CanCreateAct&&!(view.FindName("PnrInput") as TextBox)!.IsEnabled,"signed R4 read-only guards differ");
            var editRow=grid.Items.OfType<KsRowVm>().First(r=>!r.IsSection&&r.NowValue>0m);
            var qtyColumn=grid.Columns.Single(c=>Equals(c.Header,"В этом акте"));grid.ScrollIntoView(editRow,qtyColumn);grid.UpdateLayout();
            Program.PumpUntil(()=>grid.ItemContainerGenerator.ContainerFromItem(editRow) is DataGridRow,"real signed R4 quantity row");
            grid.CurrentCell=new DataGridCellInfo(editRow,qtyColumn);
            if(grid.SelectionUnit==DataGridSelectionUnit.Cell){grid.SelectedCells.Clear();grid.SelectedCells.Add(grid.CurrentCell);}else grid.SelectedItem=editRow;
            grid.Focus();Need(ReferenceEquals(grid.CurrentCell.Item,editRow)&&ReferenceEquals(grid.CurrentCell.Column,qtyColumn),"R4 exact editor cell not selected");
            var began=grid.BeginEdit();var editor=GridEditInteraction.EditingCellContent(grid);
            if(began||editor is not null){grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
            Need(!began&&editor is null&&Journal()==journal,"signed R4 quantity editor opened or journal changed");
            Need(((TextBlock)view.FindName("TotalValue")).Text==Money.Format(selected.Total),"visible R4 act total differs");
            var save=(Button)view.FindName("SaveButton");var menu=CostTabToolbarChecks.OpenMenu(save,()=>Click(save));
            Need(menu.Items.OfType<MenuItem>().Single(i=>i.Name=="ExportActMenuItem") is {IsEnabled:true,Tag:not null},"signed R4 customer export unavailable");menu.IsOpen=false;
            var more=(Button)view.FindName("MoreButton");var writes=CostTabToolbarChecks.OpenMenu(more,()=>Click(more));
            Need(!writes.Items.OfType<MenuItem>().Single(i=>i.Name=="DeleteActMenuItem").IsEnabled&&
                !writes.Items.OfType<MenuItem>().Single(i=>i.Name=="ExtraMenuItem").IsEnabled,"signed R4 writes admitted");writes.IsOpen=false;
            Console.WriteLine("FINAL_R4_SIGNED_MENU_PASS editor_refused=True journal=0");
            var captured=typeof(ActsEditorView).GetMethod("CaptureScopedReadTarget",Members)!.Invoke(view,null);
            Need(captured is not null,"displayed R4 target missing");
            var readProof=(SqlServerKsPrintData.EditorExportReadCheck)typeof(ActsEditorView).GetMethod("CaptureEditorExportProof",Members)!.Invoke(view,[captured,SqlServerKsPrintData.EditorExport.Customer])!;
            var package=Await(SqlServerKsPrintData.ReadOwnedActAsync(cs,lease.Nonce,cursor!,document,actId,selected.Number,selected.Date,false,
                requiredEditorDisplay:readProof),"read native R4 customer package");
            var terminalAct=package.Report.Acts.Single(a=>a.ContractId==document&&a.Id==actId);
            var scopedDoc=package.Scope.Documents.Single(d=>d.Id==document);
            Need(KsCustomerForms.Resolve(package)==KsCustomerForms.Form.R4&&package.Scope.LegalAgreementId==7&&
                scopedDoc.Form.Trim().Equals("r4",StringComparison.OrdinalIgnoreCase)&&scopedDoc.SmrMode=="sum"&&
                terminalAct.Signed&&terminalAct.Lines==38&&terminalAct.RoundRows&&!terminalAct.RowsExact&&
                terminalAct.Total==selected.Total&&terminalAct.Ks3Net==selected.Ks3Net&&terminalAct.Vat==selected.Vat&&terminalAct.Materials==selected.Materials&&
                terminalAct.Smr==selected.Smr&&terminalAct.Transport==selected.Transport&&terminalAct.Pnr==selected.Pnr&&package.LinesFor(actId).Count==38,
                "R4 legal scope/accepted act or native rows differ");
            Console.WriteLine($"FINAL_R4_NATIVE_PACKAGE legal=7 report_acts={package.Report.Acts.Count} rows=38 smr={terminalAct.Smr} transport={terminalAct.Transport} pnr={terminalAct.Pnr} authority_materials={terminalAct.Materials} authority_net={terminalAct.Ks3Net} authority_vat={terminalAct.Vat} authority_gross={terminalAct.Total} missing_requisites={KsExportRequisitesAudit.Missing(package).Count}");
            string path=Path.Combine(scratch,"native-r4.xlsx");
            using(var staged=Await(Task.Run(()=>ExportFilePublication.Stage(path,stream=>{using var book=KsCustomerForms.Create(package);book.SaveAs(stream); })),"stage R4 accepted render"))
            {
                var proof=Await(SqlServerKsPrintData.ProveOwnedEditorExportAsync(cs,lease.Nonce,document,actId,selected.Number,selected.Date,
                    SqlServerKsPrintData.EditorExport.Customer,[package],package.ReadCursor,package.ReadKinds,default),"prove R4 accepted render");
                Need(proof.IsCompletedContinuationOf(cursor!),"R4 terminal owner no longer current");staged.Publish();
            }
            CheckR4Workbook(path,package,actId);
            Need(Journal()==journal,"R4 native check changed journal");
            Console.WriteLine("FINAL_R4_NATIVE_FALLBACK_PASS actual_button_not_yet_proved=True");
            string actual=Path.Combine(scratch,"actual-r4.xlsx");
            RunPicker(host,view,save,statuses,"ExportActMenuItem","Сохранить КС-2 и КС-3",actual);
            CheckR4Workbook(actual,package,actId);
            Need(Journal()==journal&&view.SelectedActId==actId&&signedCheck.IsChecked==true&&
                Member(view,"_scopedEditable") is false&&Member(view,"_scopedInputs") is null&&!Directory.EnumerateFiles(scratch,".gmc-export-*").Any(),"R4 export changed signed owner/journal or left staging");
            Console.WriteLine($"FINAL_R4_ACTUAL_PASS doc={document} act={actId} rows=38 report_acts={package.Report.Acts.Count} gross={package.Report.PeriodGross} journal_unchanged=True");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            host?.Close();app?.Shutdown();
            if(scratch is not null&&Directory.Exists(scratch))
            {
                foreach(var file in Directory.EnumerateFiles(scratch))
                {Need(Path.GetDirectoryName(Path.GetFullPath(file))==scratch,"unexpected outside R4 scratch path");File.Delete(file);}
                Directory.Delete(scratch);
            }
        }
    }

    private static void CheckR4Workbook(string path,SqlServerKsPrintData.Package package,long actId)
    {
        using var book=new XLWorkbook(path);var report=package.Report;
        Need(book.Worksheets.Count==report.Acts.Count+1,"R4 wrong report sheet count");
        var actSheets=book.Worksheets.Where(s=>s.Name.StartsWith("кс-2",StringComparison.OrdinalIgnoreCase)).ToArray();
        var summary=book.Worksheets.Single(s=>s.Name.StartsWith("кс-3",StringComparison.OrdinalIgnoreCase));
        var (act,index)=report.Acts.Select((candidate,ordinal)=>(candidate,ordinal)).Single(pair=>pair.candidate.Id==actId&&pair.candidate.ContractId==33);
        var sheet=actSheets[index];var lines=package.LinesFor(actId);int row=26;int seen=0,mismatches=0;decimal expectedRows=0m,actualRows=0m;
        decimal Cents(IXLCell cell)=>decimal.Round((decimal)cell.GetDouble(),2,MidpointRounding.AwayFromZero);
        foreach(var group in lines.GroupBy(l=>l.Section))
        {
            if(group.Key!="Без системы")row++;
            foreach(var line in group)
            {
                Need(sheet.Cell(row,4).GetString()==line.Name&&sheet.Cell(row,5).GetString()==line.Unit&&
                    sheet.Cell(row,6).GetDouble()==(double)line.Quantity&&sheet.Cell(row,7).GetDouble()==(double)line.Price&&sheet.Cell(row,8).HasFormula,"R4 exact physical row identity/operands differ");
                var expected=KsFinancialPolicy.MaterialRowAmount(line.Quantity,line.Price,false,true);var actual=Cents(sheet.Cell(row,8));
                expectedRows+=expected;actualRows+=actual;if(actual!=expected)mismatches++;row++;seen++;
            }
        }
        int footer=row+(act.Smr!=0m?1:0)+(act.Transport!=0m?1:0)+(act.Pnr!=0m?1:0);
        var actGross=Cents(sheet.Cell(footer+2,8));var actVat=Cents(sheet.Cell(footer+3,8));
        var gross=Cents(summary.Cell("G29"));var vat=Cents(summary.Cell("G28"));
        Console.WriteLine($"FINAL_R4_XLSX rows={seen} row_mismatches={mismatches} row_expected={expectedRows} row_actual={actualRows} authority_materials={act.Materials} act_net={actGross-actVat} act_vat={actVat} act_gross={actGross} report_net={gross-vat} report_vat={vat} report_gross={gross} authority_net={report.PeriodNet} authority_vat={report.PeriodVat} authority_gross={report.PeriodGross}");
        Need(seen==38&&mismatches==0&&actGross==act.Total&&actVat==act.Vat&&actGross-actVat==act.Ks3Net&&
            gross==report.PeriodGross&&vat==report.PeriodVat&&gross-vat==report.PeriodNet,"R4 actual editable row or authoritative act/report totals differ");
    }

    private static void CheckKsWorkbook(string path,IReadOnlyList<SqlServerKsPrintData.Package> packages)
    {
        using var book=new XLWorkbook(path);
        Need(book.Worksheets.Count==packages.Sum(p=>p.Report.Acts.Count+1),"wrong actual report sheet count");
        var summaries=book.Worksheets.Where(s=>s.Name.StartsWith("кс-3",StringComparison.OrdinalIgnoreCase)).ToArray();
        Need(summaries.Length==packages.Count&&book.Worksheets.Select(s=>s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==book.Worksheets.Count,"wrong report identities");
        var actSheets=book.Worksheets.Where(s=>s.Name.StartsWith("кс-2",StringComparison.OrdinalIgnoreCase)).ToArray();
        Need(actSheets.Length==packages.Sum(p=>p.Report.Acts.Count),"wrong actual act sheet count");
        int actSheetIndex=0;
        static string Cached(IXLCell cell)=>cell.CachedValue.IsNumber?cell.CachedValue.GetNumber().ToString("R",CultureInfo.InvariantCulture):"<non-numeric>";
        static void TraceCell(string label,IXLCell cell)
        {
            var cached=Cached(cell);
            Console.WriteLine(FormattableString.Invariant($"FINAL_KS_XLSX_CELL {label} address={cell.Address} cached={cached} value={cell.GetDouble():R} formula={cell.FormulaA1}"));
        }
        foreach(var (w,p) in summaries.Zip(packages))
        {
            bool dns=KsCustomerForms.Resolve(p)==KsCustomerForms.Form.Dns;
            var address=dns?"G32":"G29";
            if(dns)
            {
                // Numeric-only diagnostics of the actual reopened package. Retain the
                // strict gross assertion; inspect reconciliation before exercising a picker.
                Console.WriteLine(FormattableString.Invariant($"FINAL_KS_XLSX_REPORT net={p.Report.PeriodNet} vat={p.Report.PeriodVat} gross={p.Report.PeriodGross} acts={p.Report.Acts.Count}"));
                // Capture all existing cached values BEFORE evaluating any of the formulas.
                Console.WriteLine($"FINAL_KS_XLSX_SUMMARY_CACHED net={Cached(w.Cell("G30"))} vat={Cached(w.Cell("G31"))} gross={Cached(w.Cell("G32"))}");
                foreach(var (act,actSheet) in p.Report.Acts.Zip(actSheets.Skip(actSheetIndex).Take(p.Report.Acts.Count)))
                {
                    var lines=p.LinesFor(act.Id);
                    var lineNet=lines.Sum(l=>act.RowsExact || !act.RoundRows?l.Quantity*l.Price:decimal.Round(l.Quantity*l.Price,2,MidpointRounding.AwayFromZero));
                    var footer=actSheet.CellsUsed().Single(c=>c.Address.ColumnNumber==1&&c.GetString()=="ИТОГО по акту:").Address.RowNumber;
                    Console.WriteLine(FormattableString.Invariant($"FINAL_KS_XLSX_ACT id={act.Id} signed={act.Signed} exact={act.RowsExact} round_rows={act.RoundRows} vat_top={act.VatOnTop} vat_rate={act.VatRate} lines={lines.Count} line_net={lineNet} materials={act.Materials} smr={act.Smr} transport={act.Transport} pnr={act.Pnr} authority_net={act.Ks3Net} authority_vat={act.Vat} authority_gross={act.Total} gross_adjustment={act.GrossAdjustmentCents} discount={act.DiscountPercent}"));
                    Console.WriteLine($"FINAL_KS_XLSX_ACT_CACHED id={act.Id} net={Cached(actSheet.Cell(footer,8))} vat={Cached(actSheet.Cell(footer+1,8))} gross={Cached(actSheet.Cell(footer+2,8))}");
                    TraceCell("act_net",actSheet.Cell(footer,8));TraceCell("act_vat",actSheet.Cell(footer+1,8));TraceCell("act_gross",actSheet.Cell(footer+2,8));
                }
                TraceCell("summary_net",w.Cell("G30"));TraceCell("summary_vat",w.Cell("G31"));TraceCell("summary_gross",w.Cell("G32"));
            }
            actSheetIndex+=p.Report.Acts.Count;
            Need(decimal.Round((decimal)w.Cell(address).GetDouble(),2,MidpointRounding.AwayFromZero)==p.Report.PeriodGross,"actual KS3 gross differs from accepted report");
        }
    }
    private static int CheckPdf(string path,SqlServerKsPrintData.Package package)
    {
        using var document=PdfReader.Open(path,PdfDocumentOpenMode.Import);
        Need(document.PageCount>=package.Report.Acts.Count+1&&document.Info.Title=="КС-2 + КС-3 №"+package.Report.Key,"actual PDF identity/pages differ");
        return document.PageCount;
    }
    private static int CheckVor(string path,SqlServerKsPrintData.Package package,long actId)
    {
        using var book=new XLWorkbook(path);
        var form=KsCustomerForms.Resolve(package);
        var sheet=form==KsCustomerForms.Form.R4?book.Worksheet("ВОР"):book.Worksheet(1);
        var (first,name,unit,quantity)=form switch {KsCustomerForms.Form.Dns=>(3,4,5,6),KsCustomerForms.Form.R4=>(7,6,7,8),_=>(10,2,3,4)};
        var groups=package.LinesFor(actId).Where(l=>l.Quantity>0m).GroupBy(l=>l.Section).ToArray();
        int row=first,count=0;
        foreach(var group in groups)
        {
            if(group.Key!="Без системы")row++;
            foreach(var line in group)
            {
                Need(sheet.Cell(row,name).GetString()==line.Name&&sheet.Cell(row,unit).GetString()==line.Unit&&
                    sheet.Cell(row,quantity).DataType==XLDataType.Number&&
                    (decimal)sheet.Cell(row,quantity).GetDouble()==decimal.Round(line.Quantity,4,MidpointRounding.AwayFromZero),"actual VOR physical row differs at "+row);
                row++;count++;
            }
        }
        Need(count>0,"confirmed signed act has no positive VOR lines");return count;
    }

    private static void RunPicker(Window host,ActsEditorView view,Button save,List<string> statuses,string menuName,string title,string path,bool cancel=false)
    {
        var menu=CostTabToolbarChecks.OpenMenu(save,()=>Click(save));
        var item=menu.Items.OfType<MenuItem>().Single(i=>i.Name==menuName);
        Need(item.IsEnabled&&item.Tag is not null,"actual export menu unavailable");
        var owner=new WindowInteropHelper(host).Handle;
        var thread=GetCurrentThreadId();var elapsed=Stopwatch.StartNew();int statusBase=statuses.Count;
        bool acted=false,warningHandled=false;Exception? failure=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            var dialogs=OwnedDialogs(thread,owner,title);
            if(dialogs.Length>1){Console.Error.WriteLine("Ambiguous exact owned picker; stopping only test process.");Environment.Exit(3);}
            if(!acted&&dialogs.Length==1)
            {
                var dialog=dialogs[0];
                try
                {
                    var edit=FileNameInput(dialog);
                    Need(edit!=0&&SetWindowText(edit,path),"exact visible owned filename edit unavailable");
                    Need(PostMessage(dialog,0x111,cancel?2:1,0),"owned picker action failed");
                    acted=true;
                    Console.WriteLine($"FINAL_KS_PICKER title=<{title}> edit_id={GetDlgCtrlID(edit)} cancel={cancel}");
                }
                catch(Exception ex){failure=ex;acted=true;PostMessage(dialog,0x111,2,0);}
            }
            var warnings=Application.Current.Windows.OfType<KsExportRequisitesDialog>().Where(w=>w.IsVisible&&ReferenceEquals(w.Owner,host)).ToArray();
            if(!warningHandled&&warnings.Length==1)
            {
                var dialog=warnings[0];
                string caption=cancel||failure is not null?"Отмена":"Выгрузить всё равно";
                var buttons=CostTabToolbarChecks.Walk<Button>(dialog).Where(b=>Equals(b.Content,caption)).ToArray();
                if(buttons.Length!=1){failure=new InvalidOperationException("exact requisites choice unavailable");dialog.Close();}
                else Click(buttons[0]);
                warningHandled=true;
            }
            if(elapsed.Elapsed>TimeSpan.FromSeconds(90))
            {
                Console.Error.WriteLine("Exact owned picker/export could not be completed; actual button completion NOT proved. Stopping only this test process; native fallback was separate.");
                Environment.Exit(3);
            }
        };
        timer.Start();
        try
        {
            ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke();
            Program.PumpUntil(()=>acted&&OwnedDialogs(thread,owner,title).Length==0&&Member(view,"_exportInProgress") is false&&
                (cancel||failure is not null||statuses.Skip(statusBase).Any(s=>s.StartsWith("Сохранено:")||s.StartsWith("Ошибка сохранения:")||s.StartsWith("Экспорт отменён"))),"actual KS picker "+menuName);
            if(failure is not null)throw new InvalidOperationException("exact owned picker was not handled",failure);
            Need(cancel||File.Exists(path)&&statuses.Skip(statusBase).Any(s=>s=="Сохранено: "+Path.GetFileName(path)),"actual export failed: "+string.Join(" | ",statuses.Skip(statusBase)));
        }
        finally {timer.Stop();}
    }
    // No export or default-viewer side effect: actual SaveFileDialog, exact
    // test-owned process/window/title, literal private path, Cancel only.
    internal static void CancelExactOwnedPicker(Window host,string title,string path,Action open,Func<bool> settled)
    {
        var owner=new WindowInteropHelper(host).Handle;
        var thread=GetCurrentThreadId();var elapsed=Stopwatch.StartNew();
        bool acted=false;Exception? failure=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            var dialogs=OwnedDialogs(thread,owner,title);
            if(dialogs.Length>1){Console.Error.WriteLine("Ambiguous exact owned picker; stop test process.");Environment.Exit(3);}
            if(!acted&&dialogs.Length==1)
            {
                var dialog=dialogs[0];
                try
                {
                    var edit=FileNameInput(dialog);
                    Need(edit!=0&&SetWindowText(edit,path),"exact canceled filename edit unavailable");
                    Need(PostMessage(dialog,0x111,2,0),"owned picker cancel failed");
                    Console.WriteLine($"FINAL_KS_PICKER title=<{title}> edit_id={GetDlgCtrlID(edit)} cancel=True");
                }
                catch(Exception ex){failure=ex;PostMessage(dialog,0x111,2,0);}
                acted=true;
            }
            if(elapsed.Elapsed>TimeSpan.FromSeconds(90))
            {
                Console.Error.WriteLine("Exact own picker was not resolved; no actual completion claim.");Environment.Exit(3);
            }
        };
        timer.Start();try{open();Program.PumpUntil(()=>acted&&OwnedDialogs(thread,owner,title).Length==0&&settled(),"actual owned picker Cancel "+title);
            if(failure is not null)throw new InvalidOperationException("Exact picker Cancel failed",failure);}
        finally{timer.Stop();}
    }

    private static bool Owned(nint handle,nint owner)
    {for(nint p=GetWindow(handle,4);p!=0;p=GetWindow(p,4))if(p==owner)return true;return false;}
    private static nint[] OwnedDialogs(uint thread,nint owner,string title)
    {
        var matches=new HashSet<nint>();
        bool Add(nint window)
        {
            GetWindowThreadProcessId(window,out var pid);
            if(!IsWindowVisible(window)||pid!=(uint)Environment.ProcessId||!Owned(window,owner))return true;
            var cls=new StringBuilder(64);GetClassName(window,cls,cls.Capacity);
            if(cls.ToString()!="#32770")return true;
            var caption=new StringBuilder(256);GetWindowText(window,caption,caption.Capacity);
            if(caption.ToString()==title)matches.Add(window);
            return true;
        }
        EnumThreadWindows(thread,(w,_)=>Add(w),0);EnumWindows((w,_)=>Add(w),0);return matches.ToArray();
    }
    private static nint FileNameInput(nint dialog)
    {
        var edits=new List<(nint Handle,int Id)>();
        EnumChildWindows(dialog,(control,_)=>
        {
            if(!IsWindowVisible(control))return true;
            var cls=new StringBuilder(32);GetClassName(control,cls,cls.Capacity);
            if(cls.ToString()=="Edit")edits.Add((control,GetDlgCtrlID(control)));return true;
        },0);
        var proven=edits.Where(e=>e.Id==1001).ToArray();
        return proven.Length==1?proven[0].Handle:edits.Count==1&&edits[0].Id==1148?edits[0].Handle:0;
    }
    private delegate bool Visitor(nint window,nint state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread,Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window,Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint processId);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window,uint command);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool SetWindowText(nint window,string text);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window,uint message,nint wparam,nint lparam);
}
