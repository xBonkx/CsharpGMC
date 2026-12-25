using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// One reviewed disposable copy, actual document menu/file picker/preview UI,
// no direct writer or admission injection. A confirmed receipt is required
// before any own history button, and an unknown outcome is never retried.
internal static class RuntimeExcelQuantityReviewChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_PosPairExcelC_20261226",Deployment="11541fbb60984b919b7799c2c7c82c7d";
    private static readonly Guid DatabaseId=Guid.Parse("9e023e67-c6e1-4490-ac99-4963e1335713"),Epoch=Guid.Parse("43fbc248-fa9e-4ced-a224-574c699f9081");
    private const int Document=30072,Owner=1,Position=71136,SystemId=42952;
    private const string NameHash="E59AB8A84DA31C97FF6A9CF66D640F905273DEFA2B0C9F5F968846808ED11A4B",SectionHash="7FFA67D3198344D2BFF56CFC941F13AF02A7F62C69E1C024868DE0A1B1BFB1F6",
        UnitHash="16AC2A6104B1D574AE708935212F4B7CB58B94E35343D0D321EA0C9CBFAD59A6",ExtraHash="F36A8631B66C64CBB9265294DDEC956DFD75A5A7C0A00C20A501083D875833F4";
    private const string PickerTitle="Сравнить КП со спецификацией Excel",ConfirmTitle="Подтверждение Excel";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static T Field<T>(object value,string name)=>(T)Member(value,name)!;
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("EXCEL_QTY_REVIEW_UI: "+why);}
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException("Missing "+name);
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private static T Wait<T>(Task<T> task,string label){Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"unavailable actual button "+b.Name+" "+b.Content);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static Dictionary<(string Table,long Id,string Field),SqlWriteValue> ReadImage(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT p.*,(SELECT COUNT_BIG(*) FROM dbo.procurement q WHERE q.position_id=p.id) AS qa_proc,
                (SELECT COUNT_BIG(*) FROM dbo.positions q WHERE q.parent_id=p.id OR q.stage_src=p.id) AS qa_links,
                (SELECT COUNT_BIG(*) FROM dbo.act_lines q WHERE q.position_id=p.id) AS qa_acts,
                (SELECT COUNT_BIG(*) FROM dbo.movements q WHERE q.position_id=p.id) AS qa_movements,
                (SELECT COUNT_BIG(*) FROM dbo.shipment_lines q WHERE q.position_id=p.id) AS qa_shipments
            FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT * FROM dbo.systems WHERE contract_id=@doc ORDER BY id;
            SELECT c.*,(SELECT COUNT_BIG(*) FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id) AS qa_links,
                (SELECT COUNT_BIG(*) FROM dbo.acts a WHERE a.contract_id=c.id) AS qa_acts FROM dbo.contracts c WHERE c.id=@doc;
            SELECT * FROM dbo.objects WHERE id=@owner;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@owner",Owner);
        var result=new Dictionary<(string,long,string),SqlWriteValue>();using(var r=cmd.ExecuteReader())
        {
            foreach(var table in new[]{"p","s","c","o"})
            {
                int ordinal=r.GetOrdinal("id");
                while(r.Read())
                {
                    long id=SqlInteger.ReadInt64(r,ordinal);
                    for(int i=0;i<r.FieldCount;i++)
                        result.Add((table,id,r.GetName(i)),SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i) is byte[] bytes?Convert.ToHexString(bytes):r.GetValue(i)));
                }
                Need(r.NextResult()==(table!="o"),"unexpected native snapshot resultsets");
            }
        }
        tx.Commit();return result;
    }
    private static long JournalCount(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn);
        return Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
    }
    private static void VerifyJournal(string cs,string nonce,Guid session,SqlWritePreparedCommand command,SqlWriteExecutionResult result,int count)
    {
        Need(command.Adapter is SqlEstimateIdentityCommand {IsExcelQuantityBatch:true}&&SqlWriteReceipt.IsConfirmed(session,command.Intent,result)&&result.Receipt is {Changes.Count:2},"not the exact own Excel typed receipt");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op;",conn);
        cmd.Parameters.AddWithValue("@op",command.Intent.OperationId);using var r=cmd.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint))&&r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1&&
            SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),command.Intent).Changes.SequenceEqual(result.Receipt!.Changes)&&!r.Read(),"exact persisted journal/receipt differs");
        r.Close();Need(JournalCount(cs,nonce)==count,"more than one operation per actual gesture");
    }
    private static void WriteWorkbook(string path,string section,string name,string unit)
    {
        Need(!File.Exists(path),"test workbook path unexpectedly occupied");using var book=new XLWorkbook();var sheet=book.AddWorksheet("S01 quantity");
        var headers=new[]{"№","Наименование","Ед.","Кол-во","Цена закупки","Сумма закупки","Цена розничная","Всего"};
        for(int i=0;i<headers.Length;i++)sheet.Cell(1,i+1).Value=headers[i];
        sheet.Cell(2,2).Value=section;sheet.Cell(3,2).Value=name;sheet.Cell(3,3).Value=unit;
        sheet.Cell(3,4).Value=2;sheet.Cell(3,5).Value=1;sheet.Cell(3,6).Value=2;sheet.Cell(3,7).Value=1;sheet.Cell(3,8).Value=2;
        sheet.Cell(4,2).Value="Итого";sheet.Cell(4,8).Value=2;book.SaveAs(path);
        var parsed=ExcelWorkbookReader.ReadWithFingerprint(path,default).Result.Blocks.Single();var row=ExcelExistingUpdatePlan.Flatten([parsed]).Single();
        Need(row.SourceRow==3&&row.SectionPath==section&&row.Name==name&&row.Unit==unit&&row.Quantity==2m&&row.Price==1m&&row.PurchasePrice==1m&&row.ParentOrdinal is null&&!parsed.HasUnusableFormulaCache,"synthetic workbook did not produce the exact reviewed row");
    }
    private static bool Owned(nint handle,nint owner)
    {
        if(owner==0)return false;for(nint p=GetWindow(handle,4);p!=0;p=GetWindow(p,4))if(p==owner)return true;return false;
    }
    private static nint[] NativeWindows(uint thread,nint owner)
    {
        // The Common Item Dialog may have its own STA thread or a temporary
        // owner window. Inspect only this process or an actual descendant
        // of the test owner HWND (e.g. shell-hosted dialog); never inspect an unrelated window.
        var windows=new HashSet<nint>();
        bool Add(nint w)
        {
            GetWindowThreadProcessId(w,out uint pid);
            if(IsWindowVisible(w)&&(pid==(uint)Environment.ProcessId||Owned(w,owner)))windows.Add(w);
            return true;
        }
        EnumThreadWindows(thread,(w,_)=>Add(w),0);
        EnumWindows((w,_)=>Add(w),0);
        return windows.ToArray();
    }
    private static (string Class,string Title) WindowIdentity(nint window)
    {
        var cls=new StringBuilder(64);GetClassName(window,cls,cls.Capacity);var name=new StringBuilder(256);GetWindowText(window,name,name.Capacity);
        return (cls.ToString(),name.ToString());
    }
    private static bool NativeDialog(uint thread,Window owner,string title,Func<nint,bool> act)
    {
        nint ownerHandle=new WindowInteropHelper(owner).Handle;
        var candidates=NativeWindows(thread,ownerHandle).Where(w=>WindowIdentity(w)==("#32770",title)&&
            (Owned(w,ownerHandle)||GetWindowThreadProcessId(w,out _)==thread)).ToArray();
        Need(candidates.Length<=1,"ambiguous exact owned test dialog "+title);
        if(candidates.Length==0)return false;
        try{return act(candidates[0]);}
        catch(Exception ex){EndDialog(candidates[0],title==ConfirmTitle?7:2);throw new InvalidOperationException("Owned native dialog failed",ex);}
    }
    private static nint FileNameInput(nint window,bool exactOwnedDialog,out string editIds)
    {
        var edits=new List<(nint Handle,int Id,bool Visible)>();EnumChildWindows(window,(control,_)=>
        {
            var cls=new StringBuilder(32);GetClassName(control,cls,cls.Capacity);
            if(cls.ToString()=="Edit")edits.Add((control,GetDlgCtrlID(control),IsWindowVisible(control)));
            return true;
        },0);
        // ID1001 is the proven existing Common Item Dialog filename edit.
        // The actual owned SpecificationUpdate picker on the test PC instead
        // exposed visible ID1148 and hidden ID41477. Accept that exact alternate
        // only for the same owner/title/class/STA and a unique visible Edit.
        editIds=string.Join(",",edits.Select(e=>$"{e.Id}:{e.Visible}"));
        var visible=edits.Where(e=>e.Visible).ToArray();
        if(exactOwnedDialog&&visible.Length==1&&visible[0].Id==1148)return visible[0].Handle;
        var exact=edits.Where(e=>e.Id==1001).ToArray();var filename=exact.Where(e=>e.Visible).ToArray();
        return filename.Length==1?filename[0].Handle:exact.Length==1?exact[0].Handle:0;
    }
    private static bool ChooseFile(uint thread,Window owner,string path,HashSet<string> reported)
    {
        nint ownerHandle=new WindowInteropHelper(owner).Handle;
        var candidates=new List<(nint Dialog,nint Input)>();
        foreach(var window in NativeWindows(thread,ownerHandle))
        {
            var (cls,title)=WindowIdentity(window);
            bool owned=Owned(window,ownerHandle),sameThread=GetWindowThreadProcessId(window,out _)==thread;
            // Report only handles/class/title and control IDs, never any
            // filename input, unrelated window contents or another process.
            string ids="not-a-file-dialog";nint input=0;
            if(cls=="#32770"||title==PickerTitle)input=FileNameInput(window,cls=="#32770"&&title==PickerTitle&&owned&&sameThread,out ids);
            string diagnostic=$"EXCEL_QTY_PICKER_WINDOW hwnd={window} owner_hwnd={ownerHandle} actual_owner={GetWindow(window,4)} owned={owned} same_thread={sameThread} class={cls} title=«{title}» edit_ids={ids}";
            if(reported.Add(diagnostic))Console.WriteLine(diagnostic);
            // Exact visible own-process file edit while SpecificationUpdate
            // is actually opening; existing file-dialog check proves ID1001.
            // If shell changed the caption/owner, the same STA is sufficient;
            // if shell uses another STA, require exact title or owner chain.
            if(input!=0&&(sameThread||owned||title==PickerTitle))candidates.Add((window,input));
        }
        Need(candidates.Count<=1,"ambiguous owned filename controls; no selection submitted");
        if(candidates.Count==0)return false;
        var selected=candidates[0];
        Need(SetWindowText(selected.Input,path)&&PostMessage(selected.Dialog,0x111,1,0),"identified actual own file picker but could not submit exact file");
        Console.WriteLine($"EXCEL_QTY_PICKER_SUBMIT hwnd={selected.Dialog} filename_edit_id={GetDlgCtrlID(selected.Input)} accepted=true");
        return true;
    }
    private static bool Approve(uint thread,Window owner)
    {
        bool Expected(string text)=>text.Contains("Записать новые объёмы для 1 строк",StringComparison.Ordinal);
        var themed=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,owner)&&w.Title==ConfirmTitle);
        if(themed is not null)
        {
            string text=string.Join("\n",Visuals<TextBlock>(themed).Select(t=>t.Text));var buttons=Visuals<Button>(themed).ToArray();
            bool safe=Expected(text)&&buttons.SingleOrDefault(b=>b.IsDefault)?.Content?.ToString()=="Нет";
            if(!safe){Click(buttons.Single(b=>Equals(b.Content,"Нет")));throw new InvalidOperationException("Exact single-row warning must default No");}
            Click(buttons.Single(b=>Equals(b.Content,"Да")));return true;
        }
        return NativeDialog(thread,owner,ConfirmTitle,window=>
        {
            var content=new StringBuilder();EnumChildWindows(window,(control,_)=>{var t=new StringBuilder(8192);GetWindowText(control,t,t.Capacity);content.AppendLine(t.ToString());return true;},0);
            Need(Expected(content.ToString())&&(SendMessage(window,0x400,0,0).ToInt64()&0xffff)==7,"exact single-row warning must default No");
            return EndDialog(window,6);
        });
    }
    internal static int Run()
    {
        Application? app=null;MainWindow? window=null;string? path=null;
        try
        {
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseId&&Env("GMC_COST_DEPLOYMENT")==Deployment&&Guid.Parse(Env("GMC_COST_EPOCH"))==Epoch,"only exact disposable installed PosPairExcel");
            string cs=Env("GMC_SMETA_SQL_CONNECTION");var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseId);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);string nonce=lease.Nonce;
            Need(doc is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null}&&doc.ObjectId==Owner&&doc.LegalIdentity?.AgreementId is null&&lease.Cursor.ProtocolEpoch==Epoch&&JournalCount(cs,nonce)==0,"pristine exact ordinary native owner/journal required; never replay");
            var baseline=ReadImage(cs,nonce);object? P(string field)=>baseline[("p",Position,field)].Value;
            string name=(string)P("name")!,unit=(string)P("unit")!,section=(string)baseline[("s",SystemId,"name")].Value!,originalExtra=(string)P("extra_json")!;
            Need(Hash(name)==NameHash&&Hash(section)==SectionHash&&Hash(unit)==UnitHash&&Hash(originalExtra)==ExtraHash&&Convert.ToInt64(P("system_id"))==SystemId&&Convert.ToInt32(P("source_row"))==3&&
                P("qty") is double q&&q==1d&&P("price") is double price&&price==1d&&P("purchase_price") is double purchase&&purchase==1d&&P("parent_id") is null&&P("stage_src") is null&&P("area_manual") is null&&
                P("work_price") is null&&P("work_sell") is null&&P("work_cost") is double wc&&wc==1300d&&new[]{"qa_proc","qa_links","qa_acts","qa_movements","qa_shipments"}.All(k=>Convert.ToInt64(P(k))==0),"exact pre-runtime source/root metadata changed");
            var json=JsonNode.Parse(originalExtra)!.AsObject();Need(json["src"]!.GetValue<string>()==name&&json["excel_source_name"]!.GetValue<string>()==name&&json["excel_imported_qty"]!.GetValue<string>()=="1","exact original workbook provenance absent");
            json["excel_imported_qty"]="2";string newExtra=ExcelSourceIdentity.Applied(originalExtra,name,2m);
            Need(JsonNode.DeepEquals(json,JsonNode.Parse(newExtra)),"unexpected provenance delta");
            path=Path.Combine(Path.GetTempPath(),"gmc-s01-excel-qty-"+Guid.NewGuid().ToString("N")+".xlsx");WriteWorkbook(path,section,name,unit);
            app=Program.CreateApplication();GridEditInteraction.Install();window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation();window.Show();Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"actual runtime workspace"),"workspace startup failed");
            window.RetentionOpen(Document);var host=Named<ContentControl>(window,"PageHost");Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&Member(p,"_estimate") is EstimateDocument d&&d.ContractId==Document,"actual ordinary KP ready");
            var page=(EstimateView)host.Content;var session=Field<Guid>(page,"_scopedSession");
            Need(Member(page,"_scopedFeedKinds") is IReadOnlySet<string> kinds&&kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)&&page.CanTransferDocument,"native numeric adapter unavailable");
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string key)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Member(page,key)!).ToArray();
            bool Idle()=>page.CanTransferDocument&&!page.HasUnsettledCacheWrites&&!page.HasCellRecovery&&Member(page,"_serverConflict") is false;
            bool Visible(double qty)=>Member(page,"_estimate") is EstimateDocument d&&d.PositionsInOrder.Single(p=>p.Id==Position).Qty==(decimal)qty;
            Need(History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&Visible(1),"existing own history or wrong visible input");
            Click(Named<Button>(page,"MoreActionsButton"));var menu=Field<ContextMenu>(page,"_documentActionsMenu");
            var entry=menu.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Сравнить КП со спецификацией Excel…"));Need(entry.IsEnabled,"actual Excel comparison command unavailable");
            uint thread=GetCurrentThreadId();int stage=0,stopped=0;Exception? failure=null;ExcelExistingUpdatePreviewWindow? preview=null;
            var reportedPickerWindows=new HashSet<string>();bool menuReturned=false,openingLogged=false;
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                try
                {
                    if(stage==0)
                    {
                        bool opening=Member(page,"_specificationUpdateOpening") is true;
                        if(opening&&!openingLogged){openingLogged=true;Console.WriteLine("EXCEL_QTY_UI actual_specification_opening=true");}
                        if(!opening&&menuReturned)throw new InvalidOperationException("Actual standard menu returned without opening file picker; current owner/admission refused before SQL.");
                        if(opening&&ChooseFile(thread,window,path,reportedPickerWindows)){stage=1;Console.WriteLine("EXCEL_QTY_UI exact_file_selected=true");}
                        return;
                    }
                    if(stage==1)
                    {
                        preview=Application.Current.Windows.OfType<ExcelExistingUpdatePreviewWindow>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,window));
                        if(preview is null)
                        {
                            if(menuReturned&&Member(page,"_specificationUpdateOpening") is false)throw new InvalidOperationException("Actual picker returned without a comparison preview; no Apply submitted.");
                            return;
                        }
                        stage=2;Click(Field<Button>(preview,"_compare"));return;
                    }
                    if(stage==2&&preview is not null)
                    {
                        if(Field<bool>(preview,"_busy"))return;
                        var comparison=Member(preview,"_scopedResult") as SqlServerExcelExistingUpdate.ScopedSpecificationPreview;
                        Need(comparison is {ApplyEvidence:not null,NewSection:null,Mapping:null},"native quantity-only comparison refused; no DML: "+comparison?.ApplyUnavailableReason);
                        var diff=comparison!.Differences.Single(d=>d.Source is not null);
                        Need(diff is {Kind:ExcelExistingChangeKind.Changed,ScopedApplyAllowed:true,Apply:false}&&diff.Source!.SourceRow==3&&diff.Source.Quantity==2m&&diff.Existing!.Id==Position&&comparison.Differences.Count(d=>d.ScopedApplyAllowed)==1&&
                            comparison.ApplyEvidence!.Edits is [var edit]&&edit.Existing.Id==Position&&edit.NextQuantity.MatchesNative(2d)&&edit.NextProvenance.MatchesNative(newExtra)&&JournalCount(cs,nonce)==0,"not exactly one proven selectable native quantity row");
                        var grid=Field<DataGrid>(preview,"_grid");grid.ScrollIntoView(diff,grid.Columns[1]);grid.UpdateLayout();var container=grid.ItemContainerGenerator.ContainerFromItem(diff) as DataGridRow;
                        Need(container is not null,"actual one-row approval cell not realized");var box=Visuals<CheckBox>(container!).Single();Need(box.IsEnabled&&box.IsChecked==false,"actual checkbox not independently selectable");
                        box.IsChecked=true;box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Need(diff.Apply&&Field<Button>(preview,"_confirm").IsEnabled,"actual approval checkbox did not enable Apply");
                        stage=3;preview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Field<Button>(preview,"_confirm"))));return;
                    }
                    if(stage==3&&preview is not null&&Approve(thread,preview)){stage=4;Console.WriteLine("EXCEL_QTY_UI exact_one_row_approved=true");}
                }
                catch(Exception ex){failure=ex;timer.Stop();if(stage<3&&preview is {IsVisible:true})preview.Close();}
            };
            using(var watchdog=new System.Threading.Timer(_=>{if(Interlocked.CompareExchange(ref stopped,1,0)==0){Console.Error.WriteLine("EXCEL_QTY_UI timeout stage="+stage+"; inspect exact native journal; never retry");Environment.Exit(1);}},null,TimeSpan.FromSeconds(75),Timeout.InfiniteTimeSpan))
            {
                timer.Start();try
                {
                    Console.WriteLine($"EXCEL_QTY_UI actual_menu_click=true menu_open={menu.IsOpen} can_transfer={page.CanTransferDocument} owner_hwnd={new WindowInteropHelper(window).Handle}");
                    entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));menuReturned=true;
                    Program.PumpUntil(()=>failure is not null||stage==4&&Member(page,"_specificationUpdateOpening") is false&&Idle()&&History("_scopedUndo").Length==1,"actual native Excel Apply and receipt");
                }
                finally{timer.Stop();Interlocked.Exchange(ref stopped,1);}
            }
            if(failure is not null)throw new InvalidOperationException("Actual Excel review failed",failure);
            Need(stage==4&&History("_scopedUndo").Length==1,"missing actual confirmed Excel operation; no replay");
            var ids=new HashSet<Guid>();
            void Confirm(bool changed,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int count)
            {
                Need(ids.Add(step.Command.Intent.OperationId),"reused operation ID");VerifyJournal(cs,nonce,session,step.Command,step.Result,count);
                var expected=new Dictionary<(string,long,string),SqlWriteValue>(baseline){[("p",Position,"qty")]=SqlWriteValue.From(changed?2d:1d),[("p",Position,"extra_json")]=SqlWriteValue.From(changed?newExtra:originalExtra)};
                var actual=ReadImage(cs,nonce);Need(actual.Count==expected.Count&&expected.All(x=>actual.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"native field outside own qty/provenance changed");
                var changes=step.Result.Receipt!.Changes;Need(changes.Count==2&&changes.All(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Id==Position)&&
                    changes.Any(c=>c.Target.Field=="qty"&&c.Before.MatchesNative(changed?1d:2d)&&c.After.MatchesNative(changed?2d:1d))&&
                    changes.Any(c=>c.Target.Field=="extra_json"&&c.Before.MatchesNative(changed?originalExtra:newExtra)&&c.After.MatchesNative(changed?newExtra:originalExtra))&&Visible(changed?2:1),"exact receipt or actual displayed quantity mismatch");
            }
            Confirm(true,History("_scopedUndo")[^1],1);
            void Move(bool undo,int count)
            {
                string from=undo?"_scopedUndo":"_scopedRedo",to=undo?"_scopedRedo":"_scopedUndo";int prior=History(from).Length,other=History(to).Length;
                Need(prior==1&&other==0&&Idle(),"previous genuine Excel history not settled");Click(Named<Button>(page,undo?"UndoButton":"RedoButton"));
                Program.PumpUntil(()=>Idle()&&History(from).Length==0&&History(to).Length==1,"actual own Excel "+(undo?"Undo":"Redo"));
                Confirm(!undo,History(to)[^1],count);
            }
            Move(true,2);Move(false,3);Move(true,4);
            Console.WriteLine("EXCEL_QTY_REVIEW_UI_RESULT actual_standard_menu=true actual_file_compare_checkbox_confirmation=true typed_receipts=4 position=71136 qty=1->2->1->2->1 exact_native_restore=true own_history=true no_other_fields=true");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{window?.Close();app?.Shutdown();if(path is not null&&File.Exists(path))File.Delete(path);}
    }
    private delegate bool Visitor(nint window,nint state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread,Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint processId);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window,Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window,uint command);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool SetWindowText(nint window,string text);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window,uint message,nint wparam,nint lparam);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window,uint message,nint wparam,nint lparam);
    [DllImport("user32.dll")] private static extern bool EndDialog(nint window,nint response);
}
