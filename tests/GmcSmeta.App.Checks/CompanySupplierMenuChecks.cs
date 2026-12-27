using System.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Demo;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real WPF menu + SQL + own Undo on an explicitly nonce-owned LocalDB fixture.
// Invoked only with a fresh fixture document and exact two position IDs.
internal static class CompanySupplierMenuChecks
{
    const BindingFlags Members=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    static object? M(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    static string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
    static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("COMPANY_SUPPLIER_MENU: "+message);}
    private sealed record NativeRow(long? Procurement,long? Supplier,double? Plan,double? Qty,double? Price,string? Source,
        string? Name,string? Unit,double? Fact,string? Stage,string? OrderRef,string? InvoiceRef,DateTime? PaidDate,DateTime? DueDate,
        string? Responsible,string? Replacement,bool? Direct,string? Note,string? BuyName,DateTime? PeerTouch,string? PeerUser);
    internal static int Run()
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        Application? app=null;MainWindow? window=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1" && Env("GMC_INPUT_DISPOSABLE_COPY")=="YES","isolated test only");
            var connection=Env("GMC_SMETA_SQL_CONNECTION");
            var nonce=Env("GMC_S01_TAB_NONCE");
            var epoch=Guid.Parse(Env("GMC_S01_TAB_EPOCH"));
            var document=int.Parse(Env("GMC_COMPANY_SUPPLIER_DOCUMENT"));
            var ids=Env("GMC_COMPANY_SUPPLIER_ROWS").Split(',').Select(long.Parse).Order().ToArray();
            bool existing=Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_EXISTING")=="1";
            bool newName=Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_NEW_NAME")=="1";
            bool heading=newName||Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_HEADING")=="1";
            bool ordinary=Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_ORDINARY")=="1";
            Need(!ordinary || existing && heading,"ordinary case requires existing explicit heading selection");
            Need(!newName || !ordinary && !existing,"new-name fixture requires fresh absent company roots through heading");
            Need(ids.Length==2 && ids.Distinct().Count()==2 && ids.All(id=>id>0),"exact independent pair required");
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection,nonce);
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(connection,nonce,epoch,timeout.Token).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.Kind=="kp"&&(ordinary?d.CompanyId is null:d.CompanyId>0)
                &&!d.Locked&&!d.IsStage&&!d.StageRest&&d.BaseContractId is null &&
                (!newName || d.Name=="S1 company new name supplier KP "+nonce)),"exact standalone unsigned owner KP");
            DemoMode.ConfigureOwnedProcess(lease);
            EstimateUiSettings.CheckProfileDirectory=Path.Combine(Path.GetTempPath(),"gmc-company-supplier-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(EstimateUiSettings.CheckProfileDirectory);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();
            ContextMenu? opened=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((s,e)=>opened=s as ContextMenu));
            var ctor=typeof(ContextMenuEventArgs).GetConstructor(Members,null,[typeof(object),typeof(bool)],null)??throw new InvalidOperationException("ContextMenu event unavailable");
            window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false, Width=1440,Height=900};
            window.InitializeWorkspaceNavigation();window.Show();
            var init=window.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"company supplier workspace");Need(init.GetAwaiter().GetResult(),"workspace");
            var host=(ContentControl)window.FindName("PageHost");
            window.RetentionOpen(document);
            Program.PumpUntil(()=>host.Content is EstimateView p && p.IsLoaded && !p.CacheReadOrWriteInProgress && p.CacheRowWeight>0 && Equals(M(p,"_contractId"),document),"exact company estimate");
            var page=(EstimateView)host.Content;
            ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
            Program.PumpUntil(()=>M(page,"_materialsLoading") is false && M(page,"_materialsData")!=null,"company materials");
            page.UpdateLayout();
            var grid=((EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child).MaterialsGrid;
            Need(M(page,"_materialsMode") is "kp","ungrouped Materials");
            var col=grid.Columns.First(c=>c.Visibility==Visibility.Visible&&Equals(c.Header,"Поставщик"));
            EstimateView.MaterialsRow[] Rows()=>ids.Select(id=>grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsSub&&!r.IsWork)).ToArray();
            var selected=Rows();
            var header=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.IsSystemHeader&&r.SystemId==selected[0].SystemId);
            if(heading) Need(selected.All(r=>r.SystemId==header.SystemId),"both exact roots must share the selected decorative heading");
            void CloseMenu(){opened?.SetCurrentValue(ContextMenu.IsOpenProperty,false);opened=null;}
            MenuItem? Menu(EstimateView.MaterialsRow[] selection)
            {
                CloseMenu();
                grid.UnselectAllCells();grid.ScrollIntoView(selection[0],col);grid.UpdateLayout();
                grid.CurrentCell=new(selection[0],col);grid.Focus();Keyboard.Focus(grid);
                foreach(var row in selection){var cell=new DataGridCellInfo(row,col);if(!grid.SelectedCells.Contains(cell))grid.SelectedCells.Add(cell);}
                var actual=GridSelectionScope.Rows(grid);
                Need(actual.Length==selection.Length&&selection.All(row=>actual.Contains(row))&&ContextMenuTarget.KeyboardCell(grid).IsValid,
                    "exact real selection or keyboard context focus");
                grid.RaiseEvent((ContextMenuEventArgs)ctor.Invoke([grid,true]));
                grid.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                return opened?.Items.OfType<MenuItem>().SingleOrDefault(i=>i.Header?.ToString()?.StartsWith("Назначить поставщика",StringComparison.Ordinal)==true);
            }
            Dictionary<long,NativeRow> Native()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var cmd=new SqlCommand("""
                    SELECT p.id,pr.id,pr.supplier_id,p.purchase_price,p.qty,p.price,pr.source,p.name,p.unit,
                        pr.cost_price,pr.stage,pr.order_ref,pr.invoice_ref,pr.paid_date,pr.due_date,pr.responsible,
                        pr.replacement,pr.direct_to_site,pr.note,pr.buy_name,pr.updated_at,pr.updated_by
                    FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    LEFT JOIN dbo.procurement pr ON pr.position_id=p.id WHERE sy.contract_id=@doc ORDER BY p.id
                    """,conn);
                cmd.Parameters.AddWithValue("@doc",document);using var r=cmd.ExecuteReader();
                var result=new Dictionary<long,NativeRow>();
                while(r.Read()){
                    long? L(int i)=>r.IsDBNull(i)?null:Convert.ToInt64(r.GetValue(i));
                    double? D(int i)=>r.IsDBNull(i)?null:Convert.ToDouble(r.GetValue(i));
                    string? S(int i)=>r.IsDBNull(i)?null:r.GetString(i);
                    DateTime? T(int i)=>r.IsDBNull(i)?null:r.GetDateTime(i);
                    bool? B(int i)=>r.IsDBNull(i)?null:Convert.ToBoolean(r.GetValue(i));
                    var id=L(0)!.Value;var peer=!ids.Contains(id);
                    // A legitimate selected write advances its touch metadata;
                    // the unselected existing peer may not even be touched.
                    result.Add(id,new(L(1),L(2),D(3),D(4),D(5),S(6),S(7),S(8),D(9),S(10),S(11),S(12),T(13),T(14),
                        S(15),S(16),B(17),S(18),S(19),peer?T(20):null,peer?S(21):null));
                }
                return result;
            }
            long Journal()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
                return Convert.ToInt64(cmd.ExecuteScalar());
            }
            var session=(Guid)M(page,"_scopedSession")!;
            Need(session!=Guid.Empty,"exact WPF owner session missing");
            long OwnAppliedJournal()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE client_session_id=@session AND outcome=1",conn);
                cmd.Parameters.AddWithValue("@session",session);return Convert.ToInt64(cmd.ExecuteScalar());
            }
            Dictionary<long,string> DirectorySnapshot()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var cmd=new SqlCommand("SELECT id,name FROM dbo.suppliers ORDER BY id",conn);
                using var r=cmd.ExecuteReader();
                var result=new Dictionary<long,string>();
                while(r.Read())result.Add(SqlInteger.ReadInt64(r,0),r.GetString(1));
                return result;
            }
            bool RetiredProcurement(long[] keys)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.procurement WHERE id IN(@first,@second)",conn);
                cmd.Parameters.Add("@first",SqlDbType.BigInt).Value=keys[0];
                cmd.Parameters.Add("@second",SqlDbType.BigInt).Value=keys[1];
                return SqlInteger.RequireInt64(cmd.ExecuteScalar())==0;
            }
            var before=Native();var journal=Journal();var ownJournal=OwnAppliedJournal();
            Need(ids.All(id=>before.TryGetValue(id,out var p)&&(existing?p.Procurement is >0:p.Procurement is null)),"exact native before shape");
            if(newName)Need(before.Count==3&&before.Values.All(row=>row.Procurement is null&&row.Supplier is null) &&
                ids.Select(id=>before[id].Name).ToHashSet().SetEquals(["S1 new-name supplier A","S1 new-name supplier B"]) &&
                before.Single(p=>!ids.Contains(p.Key)).Value.Name=="S1 new-name untouched peer",
                "fresh dedicated new-name owner requires two absent named roots and one untouched absent peer");
            if(!existing){Need(Menu([selected[0]]) is null,"single company first assignment must remain unavailable");CloseMenu();}
            if((existing&&heading)||newName){Need(Menu([header]) is null,"decorative heading alone must not offer supplier assignment");CloseMenu();}
            if(existing&&heading) Need(before.Count==3&&before.Where(r=>!ids.Contains(r.Key)).All(r=>r.Value.Procurement>0&&r.Value.Supplier>0),
                "the unselected native peer must also have existing procurement/supplier");
            var basis=M(page,"_scopedMaterialsSupplier");Need(basis is not null,"native supplier originals missing");
            var available=((IEnumerable<SqlSupplierChoice>)M(basis,"Directory")!).ToArray();
            var choice=newName?null:available.First(c=>ids.All(id=>before[id].Supplier!=c.Id));
            var requestedName=newName?"S1 new company supplier "+nonce:choice!.Name;
            var directoryBefore=newName?DirectorySnapshot():null;
            if(newName)Need(directoryBefore!.Values.Concat(available.Select(c=>c.Name)).All(name=>
                !StringComparer.OrdinalIgnoreCase.Equals(name,requestedName)),"new name must not resolve an existing directory supplier");
            long? assignedId=choice?.Id;
            bool Assigned()
            {
                if(newName)assignedId=DirectorySnapshot().Where(p=>p.Value==requestedName).Select(p=>(long?)p.Key).SingleOrDefault();
                return assignedId is >0 && ids.All(id=>Native()[id].Supplier==assignedId);
            }
            void VerifyNewDirectory(long supplier)
            {
                var old=directoryBefore??throw new InvalidOperationException("No new-name directory baseline.");
                var directory=DirectorySnapshot();
                Need(directory.Count==old.Count+1&&!old.ContainsKey(supplier) &&
                    directory.TryGetValue(supplier,out var name)&&name==requestedName &&
                    old.All(p=>directory.TryGetValue(p.Key,out var value)&&value==p.Value),
                    "directory must retain all old IDs/names and exactly one new supplier");
            }
            var command=Menu(existing&&!heading?selected:[header,..selected]);
            Need(command is not null&&command.Header?.ToString()?.Contains("(2)",StringComparison.Ordinal)==true,"exact two-root menu not offered");
            grid.Dispatcher.BeginInvoke(new Action(()=>{
                var prompt=Application.Current.Windows.OfType<PromptDialog>().Single();
                ((TextBox)M(prompt,"Box")!).Text=requestedName;prompt.DialogResult=true;
            }),DispatcherPriority.ApplicationIdle);
            command!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Program.PumpUntil(()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&Journal()==journal+1&&Assigned(),"two exact native supplier writes");
            Need(OwnAppliedJournal()==ownJournal+1,"exact own confirmed assignment missing");
            var supplierId=assignedId??throw new InvalidOperationException("No confirmed native supplier ID.");
            var after=Native();
            Need(after.Count==before.Count&&before.All(p=>ids.Contains(p.Key)||after[p.Key]==p.Value),"unselected rows changed");
            Need(ids.All(id=>after[id].Procurement>0&&after[id].Plan==before[id].Plan&&after[id].Qty==before[id].Qty&&after[id].Price==before[id].Price
                &&(!existing||after[id]==(before[id] with {Supplier=supplierId}))),"incorrect assigned native row/source or changed retained business fields");
            long[] VerifyNewRows(Dictionary<long,NativeRow> actual)
            {
                Need(actual.Count==before.Count&&before.All(p=>ids.Contains(p.Key)||actual[p.Key]==p.Value),
                    "new-name assignment changed unselected peer");
                Need(ids.All(id=>actual[id] is {Procurement:>0,Source:"buy",Stage:"plan",Fact:null,OrderRef:"",InvoiceRef:"",
                    PaidDate:null,DueDate:null,Responsible:"",Replacement:"",Direct:false,Note:""} row &&
                    row.Supplier==supplierId&&row.Plan==before[id].Plan&&row.Qty==before[id].Qty&&row.Price==before[id].Price &&
                    row.Name==before[id].Name&&row.Unit==before[id].Unit&&row.BuyName==before[id].Name),
                    "new-name assignment must create exact default procurement for both original positions");
                var newIds=ids.Select(id=>actual[id].Procurement!.Value).ToArray();
                Need(newIds.Distinct().Count()==2,"first assignment did not create two distinct physical procurement rows");
                VerifyNewDirectory(supplierId);return newIds;
            }
            var generated=newName?VerifyNewRows(after):null;
            CloseMenu();var undo=(Button)page.FindName("UndoButton");
            Program.PumpUntil(()=>undo.IsEnabled&&!page.HasUnsettledCacheWrites&&M(page,"HasNestedCacheActivity") is false,"exact own history ready");
            Console.WriteLine($"PRE UNDO journal={Journal()} active={M(page,"HasNestedCacheActivity")} marker={M(page,"_materialsSupplierPublication") is not null} status={((TextBlock)window.FindName("StatusText")).Text}");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try{Program.PumpUntil(()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&Journal()==journal+2&&Native().SequenceEqual(before),"company supplier exact own Undo");}
            catch{Console.WriteLine($"UNDO FAILURE journal={Journal()} status={((TextBlock)window.FindName("StatusText")).Text} marker={M(page,"_materialsSupplierPublication") is not null}");throw;}
            Need(OwnAppliedJournal()==ownJournal+2,"inverse did not create exactly one own confirmed receipt");
            if(newName)
            {
                Need(generated is not null&&RetiredProcurement(generated),"Undo left one of its generated procurement IDs live outside this owner");
                VerifyNewDirectory(supplierId);
                var redo=(Button)page.FindName("RedoButton");
                Program.PumpUntil(()=>redo.IsEnabled&&!page.HasUnsettledCacheWrites&&M(page,"HasNestedCacheActivity") is false,
                    "exact own redo history ready");
                redo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
                    Journal()==journal+3&&ids.All(id=>Native()[id].Supplier==supplierId),"company supplier exact own Redo existing directory ID");
                Need(OwnAppliedJournal()==ownJournal+3,"redo did not create exactly one own confirmed receipt");
                _=VerifyNewRows(Native());
                Need(!File.Exists(guard.ReportPath),"strict meta.rev blocked");
                Console.WriteLine($"PASS company supplier WPF first new-name assignment through heading: 2 distinct procurement IDs, untouched={before.Count-2}, exact new supplier ID={supplierId}, own Undo and Redo with same supplier, journal={journal}->{Journal()}");
                return 0;
            }
            Need(!File.Exists(guard.ReportPath),"strict meta.rev blocked");
            Console.WriteLine($"PASS {(ordinary?"ordinary":"company")} supplier WPF {(existing?heading?"existing reassignment through heading":"existing reassignment":"first assignment through heading")}: 2 selected positions, untouched={before.Count-2}, exact native own Undo, journal={journal}->{Journal()}");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
