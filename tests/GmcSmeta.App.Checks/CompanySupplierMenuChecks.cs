using System.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;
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
        string? Responsible,string? Replacement,bool? Direct,string? Note,string? BuyName,DateTime? PeerTouch,string? PeerUser,long? CatalogId,
        long? ParentId,long? SystemId,long? RowOrder);
    internal static int Run()
    {
        if(Environment.GetEnvironmentVariable("GMC_RETIRED_COMPANY_TOTALS_CHECK")=="1")
            return RuntimeRetiredCompanyTotalsChecks.Run();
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
            bool components=Environment.GetEnvironmentVariable("GMC_MATERIAL_COMPONENT_SUPPLIER_BATCH")=="1";
            bool largeComponents=Environment.GetEnvironmentVariable("GMC_MATERIAL_COMPONENT_SUPPLIER_LARGE_BATCH")=="1";
            Need(!largeComponents||components,"large component profile requires the ordinary component fixture");
            var targetCount=largeComponents?33:2;
            bool existing=components||Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_EXISTING")=="1";
            bool newName=Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_NEW_NAME")=="1";
            bool mixed=Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_MIXED")=="1";
            bool heading=mixed||newName||Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_HEADING")=="1";
            bool ordinary=components||Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_ORDINARY")=="1";
            Need(!ordinary || (existing||mixed) && heading || components,"ordinary case requires explicit existing or mixed heading selection");
            Need(!components||!heading&&!newName&&!mixed,"component batch is a separate explicit direct-child selection");
            Need(!mixed||ordinary&&!newName&&!existing,"mixed fixture is only the ordinary explicit mixed pair");
            Need(!newName || !ordinary && !existing,"new-name fixture requires fresh absent company roots through heading");
            Need(ids.Length==targetCount && ids.Distinct().Count()==targetCount && ids.All(id=>id>0),
                "exact independent selected IDs required");
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection,nonce);
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(connection,nonce,epoch,timeout.Token).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.Kind=="kp"&&(ordinary?d.CompanyId is null:d.CompanyId>0)
                &&!d.Locked&&!d.IsStage&&!d.StageRest&&d.BaseContractId is null &&
                (!newName || d.Name=="S1 company new name supplier KP "+nonce) &&
                (!mixed || d.Name=="S1 ordinary mixed heading supplier KP "+nonce) &&
                (!components || d.Name==(largeComponents?"S1 ordinary large component supplier KP ":"S1 ordinary component supplier KP ")+nonce&&
                    d.LegalIdentity?.AgreementId is null)),
                "exact standalone unsigned owner KP");
            IsolatedProfile.ConfigureOwnedProcess(lease);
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
            EstimateView.MaterialsRow[] VisibleComponents(DataGrid targetGrid)=>targetGrid.Items.OfType<EstimateView.MaterialsRow>()
                .Where(r=>r.IsSub&&!r.IsGroup&&!r.IsSystemHeader).ToArray();
            EstimateView.MaterialsRow[] Rows()=>ids.Select(id=>grid.Items.OfType<EstimateView.MaterialsRow>()
                .Single(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsGroup&&r.IsSub==components&&!r.IsWork)).ToArray();
            void CloseMenu(){opened?.SetCurrentValue(ContextMenu.IsOpenProperty,false);opened=null;}
            void ChooseGrouping(EstimateView active,string label)
            {
                CloseMenu();
                var panel=(EstimateMaterialsPanel)((Border)active.FindName("MaterialsPanel")).Child;
                ((Button)panel.FindName("MaterialsGroupingButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                active.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                var item=opened?.Items.OfType<MenuItem>().SingleOrDefault(i=>Equals(i.Header,label));
                Need(item is {IsEnabled:true},"actual grouping menu choice unavailable");
                item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));CloseMenu();
            }
            if(components)
            {
                Program.PumpUntil(()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
                    M(page,"HasNestedCacheActivity") is false,"direct component view idle");
                ChooseGrouping(page,"Развернуть всё");
                Program.PumpUntil(()=>VisibleComponents(grid).Length==targetCount+2,"actual direct component rows expanded");
            }
            var selected=Rows();
            var header=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.IsSystemHeader&&r.SystemId==selected[0].SystemId);
            if(heading) Need(selected.All(r=>r.SystemId==header.SystemId),"both exact roots must share the selected decorative heading");
            MenuItem? Menu(EstimateView.MaterialsRow[] selection)=>MenuOn(grid,col,selection);
            MenuItem? MenuOn(DataGrid targetGrid,DataGridColumn targetCol,EstimateView.MaterialsRow[] selection)
            {
                CloseMenu();
                targetGrid.UnselectAllCells();targetGrid.ScrollIntoView(selection[0],targetCol);targetGrid.UpdateLayout();
                targetGrid.CurrentCell=new(selection[0],targetCol);targetGrid.Focus();Keyboard.Focus(targetGrid);
                foreach(var row in selection){var cell=new DataGridCellInfo(row,targetCol);if(!targetGrid.SelectedCells.Contains(cell))targetGrid.SelectedCells.Add(cell);}
                var actual=GridSelectionScope.Rows(targetGrid);
                Need(actual.Length==selection.Length&&selection.All(row=>actual.Contains(row))&&ContextMenuTarget.KeyboardCell(targetGrid).IsValid,
                    "exact real selection or keyboard context focus");
                targetGrid.RaiseEvent((ContextMenuEventArgs)ctor.Invoke([targetGrid,true]));
                targetGrid.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                return opened?.Items.OfType<MenuItem>().SingleOrDefault(i=>i.Header?.ToString()?.StartsWith("Назначить поставщика",StringComparison.Ordinal)==true);
            }
            // The fixture is tiny, but a sort of all wide native LOB columns
            // on a large pilot database can demand an unrelated memory grant.
            // Read ALL document rows under the exact document join; sort the
            // completed result in memory, never trim the peer or target set.
            const int ReadTimeoutSeconds=5;
            Dictionary<long,NativeRow> Native(string phase,int? targetDocument=null)
            {
                Console.WriteLine($"PHASE {phase}: exact native document read start");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var cmd=new SqlCommand("""
                    SELECT p.id,pr.id,pr.supplier_id,p.purchase_price,p.qty,p.price,pr.source,p.name,p.unit,
                        pr.cost_price,pr.stage,pr.order_ref,pr.invoice_ref,pr.paid_date,pr.due_date,pr.responsible,
                        pr.replacement,pr.direct_to_site,pr.note,pr.buy_name,pr.updated_at,pr.updated_by,p.catalog_item_id,p.parent_id,p.system_id,p.[order]
                    FROM dbo.systems sy JOIN dbo.positions p ON p.system_id=sy.id
                    LEFT JOIN dbo.procurement pr ON pr.position_id=p.id WHERE sy.contract_id=@doc
                    OPTION (FORCE ORDER, LOOP JOIN, MAXDOP 1)
                    """,conn){CommandTimeout=ReadTimeoutSeconds};
                cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=targetDocument??document;
                using var r=cmd.ExecuteReader();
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
                        S(15),S(16),B(17),S(18),S(19),peer?T(20):null,peer?S(21):null,L(22),L(23),L(24),L(25)));
                }
                Console.WriteLine($"PHASE {phase}: exact native document read complete rows={result.Count}");
                return result.OrderBy(p=>p.Key).ToDictionary(p=>p.Key,p=>p.Value);
            }
            var session=(Guid)M(page,"_scopedSession")!;
            Need(session!=Guid.Empty,"exact WPF owner session missing");
            (long Total,long OwnApplied) Journal()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var cmd=new SqlCommand("""
                    SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN client_session_id=@session AND outcome=1 THEN 1 END)
                    FROM dbo.gmc_write_operations OPTION (MAXDOP 1)
                    """,conn){CommandTimeout=ReadTimeoutSeconds};
                cmd.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
                using var r=cmd.ExecuteReader();Need(r.Read(),"journal counters missing");
                var result=(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1));
                Need(!r.Read()&&!r.NextResult(),"ambiguous journal counters");return result;
            }
            Dictionary<long,string> DirectorySnapshot(string phase)
            {
                Console.WriteLine($"PHASE {phase}: exact directory read start");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var cmd=new SqlCommand("SELECT id,name FROM dbo.suppliers OPTION (MAXDOP 1)",conn){CommandTimeout=ReadTimeoutSeconds};
                using var r=cmd.ExecuteReader();
                var result=new Dictionary<long,string>();
                while(r.Read())result.Add(SqlInteger.ReadInt64(r,0),r.GetString(1));
                Console.WriteLine($"PHASE {phase}: exact directory read complete rows={result.Count}");
                return result.OrderBy(p=>p.Key).ToDictionary(p=>p.Key,p=>p.Value);
            }
            bool RetiredProcurement(long[] keys,string phase)
            {
                Console.WriteLine($"PHASE {phase}: verify retired generated IDs");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.procurement WHERE id IN(@first,@second) OPTION (MAXDOP 1)",conn){CommandTimeout=ReadTimeoutSeconds};
                cmd.Parameters.Add("@first",SqlDbType.BigInt).Value=keys[0];
                cmd.Parameters.Add("@second",SqlDbType.BigInt).Value=keys.Length==1?keys[0]:keys[1];
                return SqlInteger.RequireInt64(cmd.ExecuteScalar())==0;
            }
            bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&M(page,"HasNestedCacheActivity") is false;
            Program.PumpUntil(Idle,"baseline exact idle owner");
            var before=Native("baseline");
            Console.WriteLine("PHASE baseline: journal counters read start");
            var baseline=Journal();
            if(components)Need(baseline.OwnApplied==0,"fresh component history session required");
            Console.WriteLine($"PHASE baseline: journal={baseline.Total} own={baseline.OwnApplied}");
            var last=baseline;
            void AwaitOwnReceipt(int step,string phase)
            {
                // The Dispatcher ticks only watch local activity and the cheap
                // journal counters. They never reread the document or directory.
                // Once the exact two counters are witnessed, a single terminal
                // native/document read is owed. No write or query retry on error.
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                long nextProbe=0;var expected=(Total:baseline.Total+step,OwnApplied:baseline.OwnApplied+step);
                Console.WriteLine($"PHASE {phase}: wait own applied journal={expected.Total} own={expected.OwnApplied}");
                Exception? probeFailure=null;
                try
                {
                    Program.PumpUntil(()=>
                    {
                        if(probeFailure is not null)return true;
                        if(!Idle())return false;
                        if(last==expected)return true;
                        // Leave time for the bounded connection and command
                        // before the enclosing 60-second Dispatcher timeout.
                        if(elapsed.ElapsedMilliseconds<nextProbe||elapsed.Elapsed>=TimeSpan.FromSeconds(48))return false;
                        nextProbe=elapsed.ElapsedMilliseconds+250;
                        try
                        {
                            last=Journal();
                            Need(last.Total<=expected.Total&&last.OwnApplied<=expected.OwnApplied,"unexpected extra journal operation");
                            return last==expected;
                        }
                        catch(Exception ex){probeFailure=ex;return true;}
                    },"exact own receipt "+phase);
                    if(probeFailure is not null)throw new InvalidOperationException("Bounded journal probe failed: "+phase,probeFailure);
                    Need(last==expected,"missing exact applied journal counters");
                    Console.WriteLine($"PHASE {phase}: confirmed own receipt journal={last.Total} own={last.OwnApplied}");
                }
                catch
                {
                    Console.WriteLine($"PHASE {phase} STOP: last observed journal={last.Total} own={last.OwnApplied}; status={((TextBlock)window.FindName("StatusText")).Text}; no retry");
                    throw;
                }
            }
            Need(ids.All(id=>before.TryGetValue(id,out var p)&&(mixed|| (existing?p.Procurement is >0:p.Procurement is null))),"exact native before shape");
            if(mixed)Need(before.Count==3&&ids.Count(id=>before[id].Procurement>0)==1&&ids.Count(id=>before[id].Procurement is null)==1&&
                before.Single(p=>!ids.Contains(p.Key)).Value is {Procurement:>0,Supplier:>0,Name:"S1 mixed untouched peer"} &&
                ids.Any(id=>before[id] is {Procurement:>0,Supplier:>0,Name:"S1 mixed existing root"}) &&
                ids.Any(id=>before[id] is {Procurement:null,Name:"S1 mixed absent root",CatalogId:>0}),"mixed fixture must have one exact existing target, catalog-bearing absent target and existing peer");
            if(newName)Need(before.Count==3&&before.Values.All(row=>row.Procurement is null&&row.Supplier is null) &&
                ids.Select(id=>before[id].Name).ToHashSet().SetEquals(["S1 new-name supplier A","S1 new-name supplier B"]) &&
                before.Single(p=>!ids.Contains(p.Key)).Value.Name=="S1 new-name untouched peer",
                "fresh dedicated new-name owner requires two absent named roots and one untouched absent peer");
            if(!existing&&!mixed){Need(Menu([selected[0]]) is null,"single company first assignment must remain unavailable");CloseMenu();}
            if((existing&&heading)||newName||mixed||components){Need(Menu([header]) is null,"decorative heading alone must not offer supplier assignment");CloseMenu();}
            if(existing&&heading) Need(before.Count==3&&before.Where(r=>!ids.Contains(r.Key)).All(r=>r.Value.Procurement>0&&r.Value.Supplier>0),
                "the unselected native peer must also have existing procurement/supplier");
            if(components)
            {
                string[] expectedNames=["S1 supplier component A","S1 supplier component B",
                    ..Enumerable.Range(1,targetCount-2).Select(i=>$"S1 supplier component extra {i:D2}")];
                Need(before.Count==targetCount+4&&ids.Select(id=>before[id].Name).ToHashSet().SetEquals(expectedNames)&&
                    ids.All(id=>before[id] is {Procurement:>0,Supplier:>0,ParentId:>0,Fact:null,Source:"buy",Stage:"plan"})&&
                    ids.Select(id=>before[id].Procurement).Distinct().Count()==targetCount&&
                    ids.Select(id=>before[id].Supplier).Distinct().Count()==1&&ids.Select(id=>before[id].ParentId).Distinct().Count()==2&&
                    before.Values.Single(r=>r.Name=="S1 supplier component peer") is {Procurement:>0,Supplier:>0,ParentId:>0,Note:"unchanged peer cost note"}&&
                    before.Values.Single(r=>r.Name=="S1 absent supplier component") is {Procurement:null,ParentId:>0},
                    "exact existing components under different parents, retained peer and absent child");
                var absent=grid.Items.OfType<EstimateView.MaterialsRow>().Single(row=>row.PositionId==
                    before.Single(p=>p.Value.Name=="S1 absent supplier component").Key&&row.IsSub);
                var root=grid.Items.OfType<EstimateView.MaterialsRow>().Single(row=>row.PositionId==
                    before.Single(p=>p.Value.Name=="S1 component parent A").Key&&!row.IsSub&&!row.IsGroup);
                Need(Menu([selected[0],absent]) is not {IsEnabled:true},"mixed existing and absent child assignment enabled");
                Need(Menu([selected[0],root]) is not {IsEnabled:true},"mixed root/component assignment enabled");
                Need(Menu([header,selected[0],absent]) is not {IsEnabled:true},"heading hid an unproved component");
                Need(Menu([header,selected[0],root]) is not {IsEnabled:true},"heading hid a mixed physical selection");
                if(largeComponents)
                {
                    Need(Menu([header,..selected,absent]) is not {IsEnabled:true},"large selection silently narrowed away absent component");
                    Need(Menu([header,..selected,root]) is not {IsEnabled:true},"large selection silently narrowed away root");
                }
                Need(Menu(selected) is {IsEnabled:true},"exact physical component batch not offered");
                Need(Menu([header,..selected]) is {IsEnabled:true},"decorative heading hid exact component batch");
                ChooseGrouping(page,"По поставщику");
                Program.PumpUntil(()=>M(page,"_materialsMode") is "sup"&&Idle(),"supplier grouped Materials view");
                var grouped=VisibleComponents(grid).Where(row=>ids.Contains(row.PositionId)).ToArray();
                if(grouped.Length==targetCount)Need(Menu(grouped) is not {IsEnabled:true},"grouped component batch assignment enabled");
                // The normal grouped view omits direct child rows; don't
                // synthesize a selection of invisible physical components.
                ChooseGrouping(page,"Как в КП (по системам)");
                Program.PumpUntil(()=>M(page,"_materialsMode") is "kp"&&Idle(),"return to document order");
                ChooseGrouping(page,"Развернуть всё");
                Program.PumpUntil(()=>VisibleComponents(grid).Length==targetCount+2,"exact component rows restored");
                selected=Rows();
                header=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.IsSystemHeader&&r.SystemId==selected[0].SystemId);
                CloseMenu();
            }
            var basis=M(page,"_scopedMaterialsSupplier");Need(basis is not null,"native supplier originals missing");
            if(components)
                Need(M(basis,"Originals") is IReadOnlyDictionary<long,SqlProcurementFieldOriginal> componentOriginals &&
                    ids.All(id=>componentOriginals.TryGetValue(id,out var prior)&&prior.MaterialCompanyId is null&&
                        prior.NativeParentId==before[id].ParentId&&prior.ProcurementId==before[id].Procurement),
                    "component batch missing exact published native originals");
            if(mixed)
            {
                var existingId=ids.Single(id=>before[id].Procurement>0);var absentId=ids.Single(id=>before[id].Procurement is null);
                var markup=M(page,"_scopedMaterialsMarkup");
                Need(markup is not null&&ReferenceEquals(M(markup,"Cursor"),M(basis,"Cursor")),"mixed native markup/cursor absent");
                Need(M(basis,"Originals") is IReadOnlyDictionary<long,SqlProcurementFieldOriginal> originals&&
                    originals.TryGetValue(existingId,out var previous)&&previous.MaterialCompanyId is null&&previous.ProcurementId==before[existingId].Procurement&&
                    M(basis,"Absent") is IReadOnlyDictionary<long,SqlMaterialSupplierAbsence> absences&&absences.TryGetValue(absentId,out var missing)&&
                    missing.MaterialCompanyId is null&&(missing.OrdinaryRootForm is "" or "kp")&&
                    M(markup,"Originals") is IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands&&operands.TryGetValue(absentId,out var operand)&&
                    operand.ProcurementId is null&&Equals(operand.Sale.Identity.CatalogId.Value,before[absentId].CatalogId),
                    "mixed actual published native procurement/absence/markup/catalog proof missing");
            }
            var available=((IEnumerable<SqlSupplierChoice>)M(basis,"Directory")!).ToArray();
            var choice=newName?null:available.First(c=>ids.All(id=>before[id].Supplier!=c.Id));
            var requestedName=newName?"S1 new company supplier "+nonce:choice!.Name;
            var directoryBefore=newName||mixed||components?DirectorySnapshot("baseline"):null;
            if(newName)Need(directoryBefore!.Values.Concat(available.Select(c=>c.Name)).All(name=>
                !StringComparer.OrdinalIgnoreCase.Equals(name,requestedName)),"new name must not resolve an existing directory supplier");
            void VerifyNewDirectory(long supplier,Dictionary<long,string> directory)
            {
                var old=directoryBefore??throw new InvalidOperationException("No new-name directory baseline.");
                Need(directory.Count==old.Count+1&&!old.ContainsKey(supplier) &&
                    directory.TryGetValue(supplier,out var name)&&name==requestedName &&
                    old.All(p=>directory.TryGetValue(p.Key,out var value)&&value==p.Value),
                    "directory must retain all old IDs/names and exactly one new supplier");
            }
            var command=Menu(existing&&!heading&&!components?selected:[header,..selected]);
            Need(command is {IsEnabled:true}&&command.Header?.ToString()?.Contains($"({targetCount})",StringComparison.Ordinal)==true,
                components?"exact component assignment menu count not offered":"exact two-root menu not offered");
            grid.Dispatcher.BeginInvoke(new Action(()=>{
                var prompt=Application.Current.Windows.OfType<PromptDialog>().Single();
                ((TextBox)M(prompt,"Box")!).Text=requestedName;prompt.DialogResult=true;
            }),DispatcherPriority.ApplicationIdle);
            Console.WriteLine("PHASE save: invoke actual supplier menu once");
            command!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            AwaitOwnReceipt(1,"save");
            var after=Native("save");
            var directoryAfter=newName||mixed?DirectorySnapshot("save"):null;
            var supplierId=newName?directoryAfter!.Single(p=>p.Value==requestedName).Key:choice!.Id;
            Need(supplierId>0&&ids.All(id=>after.TryGetValue(id,out var row)&&row.Supplier==supplierId),"exact native supplier assignment missing");
            Need(after.Count==before.Count&&before.All(p=>ids.Contains(p.Key)||after[p.Key]==p.Value),"unselected rows changed");
            Need(ids.All(id=>after[id].Procurement>0&&after[id].Plan==before[id].Plan&&after[id].Qty==before[id].Qty&&after[id].Price==before[id].Price
                &&(before[id].Procurement is null||after[id]==(before[id] with {Supplier=supplierId}))),"incorrect assigned native row/source or changed retained business fields");
            long[] VerifyNewRows(Dictionary<long,NativeRow> actual,long[] targets,Dictionary<long,string> directory)
            {
                Need(actual.Count==before.Count&&before.All(p=>ids.Contains(p.Key)||actual[p.Key]==p.Value),
                    "new-name assignment changed unselected peer");
                Need(targets.All(id=>actual[id] is {Procurement:>0,Source:"buy",Stage:"plan",Fact:null,OrderRef:"",InvoiceRef:"",
                    PaidDate:null,DueDate:null,Responsible:"",Replacement:"",Direct:false,Note:""} row &&
                    row.Supplier==supplierId&&row.Plan==before[id].Plan&&row.Qty==before[id].Qty&&row.Price==before[id].Price &&
                    row.Name==before[id].Name&&row.Unit==before[id].Unit&&row.CatalogId==before[id].CatalogId&&row.BuyName==before[id].Name),
                    "first assignment must create exact default procurement for each previously absent position");
                var newIds=targets.Select(id=>actual[id].Procurement!.Value).ToArray();
                Need(newIds.Distinct().Count()==targets.Length,"first assignment did not create distinct physical procurement rows");
                if(newName)VerifyNewDirectory(supplierId,directory);
                else Need(directory.SequenceEqual(directoryBefore!),"existing directory changed during mixed assignment");
                return newIds;
            }
            var generated=newName||mixed?VerifyNewRows(after,ids.Where(id=>before[id].Procurement is null).ToArray(),directoryAfter!):null;
            if(components)
            {
                Need(DirectorySnapshot("save").SequenceEqual(directoryBefore!),"known supplier component assignment changed directory");
                Program.PumpUntil(()=>Rows().All(r=>r.Supplier==choice!.Name),"component assignments visually confirmed");
            }
            if(mixed)Program.PumpUntil(()=>Rows().All(r=>r.Supplier==choice!.Name),"mixed supplier visible confirmation");
            CloseMenu();var undo=(Button)page.FindName("UndoButton");
            Program.PumpUntil(()=>undo.IsEnabled&&!page.HasUnsettledCacheWrites&&M(page,"HasNestedCacheActivity") is false,"exact own history ready");
            Console.WriteLine($"PRE UNDO journal={last.Total} active={M(page,"HasNestedCacheActivity")} marker={M(page,"_materialsSupplierPublication") is not null} status={((TextBlock)window.FindName("StatusText")).Text}");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AwaitOwnReceipt(2,"undo");
            var undone=Native("undo");
            Need(undone.SequenceEqual(before),"exact own Undo did not restore native document preimage");
            if(components)
            {
                Need(DirectorySnapshot("undo").SequenceEqual(directoryBefore!),"component Undo changed existing directory");
                Program.PumpUntil(()=>Rows().All(r=>r.Supplier==directoryBefore![before[r.PositionId].Supplier!.Value]),
                    "component supplier exact visible Undo");
                var redo=(Button)page.FindName("RedoButton");
                Program.PumpUntil(()=>redo.IsEnabled&&Idle(),"component own redo ready");
                redo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AwaitOwnReceipt(3,"component redo");
                Need(Native("component redo").SequenceEqual(after)&&DirectorySnapshot("component redo").SequenceEqual(directoryBefore!),
                    "component Redo did not restore the exact native postimage");
                Program.PumpUntil(()=>undo.IsEnabled&&Idle(),"component second own undo ready");
                undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AwaitOwnReceipt(4,"component final undo");
                Need(Native("component final undo").SequenceEqual(before)&&DirectorySnapshot("component final undo").SequenceEqual(directoryBefore!),
                    "component final Undo did not restore the isolated fixture");
                // Every committed operation must address the complete exact
                // physical supplier set, not just the visible rows or the
                // first chunk. Unchanged source is not an invalidation.
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
                using(var evidence=new SqlCommand("""
                    SELECT operation_id,request_hash,notification FROM dbo.gmc_write_operations
                    WHERE client_session_id=@session AND outcome=1 ORDER BY created_at,operation_id;
                    """,conn){CommandTimeout=ReadTimeoutSeconds})
                {
                    evidence.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
                    var expectedTargets=ids.Select(id=>new SqlWriteTarget(SqlWriteEntity.Procurement,
                        before[id].Procurement!.Value,"supplier_id")).ToHashSet();
                    using var reader=evidence.ExecuteReader();
                    var operations=new HashSet<Guid>();
                    while(reader.Read())
                    {
                        var operation=reader.GetGuid(0);
                        Need(operations.Count<4&&operations.Add(operation),"unexpected component operation");
                        var notification=SqlWriteNotificationCodec.Decode(reader.GetFieldValue<byte[]>(2),
                            operation,session,epoch,Convert.ToHexString(reader.GetFieldValue<byte[]>(1)),0);
                        Need(notification.Targets.Count==targetCount&&expectedTargets.SetEquals(notification.Targets),
                            "component receipt omitted a selected target or wrote an unrelated field");
                    }
                    Need(operations.Count==4&&!reader.NextResult(),"missing exact component notifications");
                }
                // Negative linked boundary in a distinctly named, unused
                // native KP with its own separate ordinary base, not the
                // previously edited standalone owner.
                var linked=lease.Documents.Single(d=>d.Name=="S1 linked component supplier KP "+nonce&&
                    d.Kind=="kp"&&d.BaseContractId>0&&d.CompanyId is null&&!d.Locked&&!d.IsStage);
                var linkedBefore=Native("linked before",linked.Id);
                var linkedIds=linkedBefore.Where(p=>p.Value.Name is "S1 supplier component A" or "S1 supplier component B")
                    .Select(p=>p.Key).Order().ToArray();
                Need(linkedIds.Length==2&&linkedIds.All(id=>linkedBefore[id] is {Procurement:>0,Supplier:>0,ParentId:>0}),
                    "exact linked negative components missing");
                CloseMenu();window.RetentionOpen(linked.Id);
                Program.PumpUntil(()=>host.Content is EstimateView other&&other.IsLoaded&&!other.CacheReadOrWriteInProgress&&
                    other.CacheRowWeight>0&&Equals(M(other,"_contractId"),linked.Id),"exact linked negative owner");
                var linkedPage=(EstimateView)host.Content;
                ((RadioButton)linkedPage.FindName("MaterialsModeTab")).IsChecked=true;
                Program.PumpUntil(()=>M(linkedPage,"_materialsLoading") is false&&M(linkedPage,"_materialsData")!=null,
                    "linked negative Materials view");
                Program.PumpUntil(()=>!linkedPage.CacheReadOrWriteInProgress&&!linkedPage.HasUnsettledCacheWrites&&
                    M(linkedPage,"HasNestedCacheActivity") is false,"linked negative view idle");
                if(M(linkedPage,"_materialsMode") is not "kp")
                {
                    ChooseGrouping(linkedPage,"Как в КП (по системам)");
                    Program.PumpUntil(()=>M(linkedPage,"_materialsMode") is "kp"&&
                        !linkedPage.CacheReadOrWriteInProgress&&M(linkedPage,"HasNestedCacheActivity") is false,
                        "linked negative document grouping");
                }
                ChooseGrouping(linkedPage,"Развернуть всё");
                var linkedGrid=((EstimateMaterialsPanel)((Border)linkedPage.FindName("MaterialsPanel")).Child).MaterialsGrid;
                Program.PumpUntil(()=>VisibleComponents(linkedGrid).Length==4,"linked negative components visible");
                var linkedCol=linkedGrid.Columns.First(c=>c.Visibility==Visibility.Visible&&Equals(c.Header,"Поставщик"));
                Need(MenuOn(linkedGrid,linkedCol,linkedIds.Select(id=>VisibleComponents(linkedGrid).Single(row=>row.PositionId==id)).ToArray())
                    is not {IsEnabled:true},"linked component batch assignment enabled");
                CloseMenu();
                Need(Native("linked unchanged",linked.Id).SequenceEqual(linkedBefore)&&Journal()==last,
                    "negative linked menu changed a native row or acquired a receipt");
                Need(!File.Exists(guard.ReportPath),"strict meta.rev blocked");
                Console.WriteLine($"PASS ordinary material component supplier WPF explicit batch: {targetCount} retained procurement IDs under different parents, known supplier, untouched peer, own Undo/Redo/Undo, decorative heading allowed, root/absence/group/link exclusions, journal={baseline.Total}->{last.Total}");
                return 0;
            }
            if(mixed)
            {
                Need(generated is {Length:1}&&RetiredProcurement(generated,"undo"),"mixed Undo failed to retire exactly its newly generated procurement");
                Need(DirectorySnapshot("undo").SequenceEqual(directoryBefore!),"mixed Undo changed existing directory identities");
                Program.PumpUntil(()=>Rows().All(r=>r.Supplier==(before[r.PositionId].Supplier is long id?directoryBefore![id]:"")),
                    "mixed supplier exact visible Undo");
                Need(!File.Exists(guard.ReportPath),"strict meta.rev blocked");
                Console.WriteLine($"PASS ordinary mixed supplier WPF heading: existing procurement preserved, new ID={generated![0]} retired by exact own Undo, untouched peer, journal={baseline.Total}->{last.Total}");
                return 0;
            }
            if(newName)
            {
                Need(generated is not null&&RetiredProcurement(generated,"undo"),"Undo left one of its generated procurement IDs live outside this owner");
                VerifyNewDirectory(supplierId,DirectorySnapshot("undo"));
                var redo=(Button)page.FindName("RedoButton");
                Program.PumpUntil(()=>redo.IsEnabled&&!page.HasUnsettledCacheWrites&&M(page,"HasNestedCacheActivity") is false,
                    "exact own redo history ready");
                Console.WriteLine("PHASE redo: invoke own redo once");
                redo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AwaitOwnReceipt(3,"redo");
                var redone=Native("redo");
                var redoneIds=VerifyNewRows(redone,ids,DirectorySnapshot("redo"));
                Need(generated is not null&&!redoneIds.Intersect(generated).Any()&&RetiredProcurement(generated,"redo"),
                    "redo reused one retired physical procurement ID");
                Need(!File.Exists(guard.ReportPath),"strict meta.rev blocked");
                Console.WriteLine($"PASS company supplier WPF first new-name assignment through heading: 2 distinct procurement IDs, untouched={before.Count-2}, exact new supplier ID={supplierId}, own Undo and Redo with same supplier, journal={baseline.Total}->{last.Total}");
                return 0;
            }
            Need(!File.Exists(guard.ReportPath),"strict meta.rev blocked");
            Console.WriteLine($"PASS {(ordinary?"ordinary":"company")} supplier WPF {(existing?heading?"existing reassignment through heading":"existing reassignment":"first assignment through heading")}: 2 selected positions, untouched={before.Count-2}, exact native own Undo, journal={baseline.Total}->{last.Total}");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
