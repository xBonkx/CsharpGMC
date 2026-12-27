using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static partial class RuntimeKsVolumeFinalQaChecks
{
    // Real signed KS-2 same-position grouping and filter re-projection.
    // No export, sign, modal or write command is invoked.
    internal static int RunSameGroups(string manifestPath)
    {
        Application? app=null;Window? host=null;var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact reviewed signed grouping fixture only");
            string marker=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,"finalQAKsVolume-attempt.json");Need(!File.Exists(marker),"consumed mutation fixture");
            var target=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);Need(doc.ObjectId==ObjectId&&doc.CompanyId==Company&&doc.Kind==Kind&&doc.Positions==PositionCount&&doc.LegalIdentity?.AgreementId==Agreement,"native grouping owner differs");
            var baseline=Read(cs,lease.Nonce);Need(baseline.Journal==0&&baseline.Lines==LineCount&&baseline.Cells[("line",Line,"qty")].MatchesNative((double)Before),"native baseline not pristine");
            try
            {
            string scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-ks-samegroups-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(scratch);EstimateUiSettings.CheckProfileDirectory=scratch;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();var view=new ActsEditorView();
            host=new Window{Content=view,Width=1250,Height=820,ShowInTaskbar=false};host.Show();host.Activate();view.ShowActSelector(true);
            var bind=view.BindOwnedSchema32ReadOnlyAsync(cs,lease.Nonce,Document,doc.Title,1);
            Program.PumpUntil(()=>bind.IsCompleted,"open exact signed KS2 grouping owner");bind.GetAwaiter().GetResult();
            Program.PumpUntil(()=>view.SelectedActId==1&&view.ScopedReadCursor is {IsPartial:false}&&view.CanNavigateWorkspace&&!view.HasCacheActivity,"native KS2 grouping ready");
            var signed=(CheckBox)view.FindName("SignedCheck");var grid=(DataGrid)view.FindName("ActGrid");
            var act=view.ActsSnapshot.Single(a=>a.Id==1&&a.ContractId==Document);
            Need(act is {Signed:true,Lines:192}&&signed.IsChecked==true&&!signed.IsEnabled&&M(view,"_scopedEditable") is false&&M(view,"_scopedInputs") is null&&view.ScopedReadCursor!.IsSameCompletedCheckpoint(baseline.Cursor),"actual signed owner differs");
            var sheet=(SqlServerActs.ActSheetData)M(view,"_sheet")!;
            Need(sheet.NativeOwner==(Document,1)&&sheet.Form==Form&&sheet.Positions.Count==PositionCount,"actual signed sheet differs");
            var native=sheet.Positions.ToDictionary(p=>p.PositionId);
            Need(M(view,"_roundRows") is true,"exact signed DNS display rounding mode changed");
            var same=(ToggleButton)view.FindName("SamePositionsToggle");var inAct=(ToggleButton)view.FindName("OnlyActToggle");
            var rest=(ToggleButton)view.FindName("OnlyRestToggle");var outside=(ToggleButton)view.FindName("OnlyRestOutsideToggle");
            var allButton=(Button)view.FindName("AllPositionsButton");var search=(TextBox)view.FindName("SearchBox");
            void Settle()=>Program.PumpUntil(()=>!view.HasCacheActivity&&M(view,"_building") is false&&M(view,"_actSearchPending") is false,"actual grouping/filter settle");
            void Toggle(ToggleButton control,bool wanted)
            {
                Need(control.IsEnabled&&control.IsVisible,"actual grouping control unavailable "+control.Name);
                if(control.IsChecked!=wanted)((IToggleProvider)new ToggleButtonAutomationPeer(control).GetPattern(PatternInterface.Toggle)!).Toggle();
                Program.PumpUntil(()=>control.IsChecked==wanted,"actual grouping/filter state "+control.Name);
                Settle();Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            }
            KsRowVm[] Rows()=>grid.Items.OfType<KsRowVm>().Where(r=>!r.IsSection).ToArray();
            void All(){Click(allButton);Program.PumpUntil(()=>inAct.IsChecked!=true&&rest.IsChecked!=true&&outside.IsChecked!=true,"actual all filter reset");Settle();Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);Need(inAct.IsChecked!=true&&rest.IsChecked!=true&&outside.IsChecked!=true,"actual all filter not reset");}
            Toggle(same,false);Need(search.Text.Length==0,"unexpected search in isolated profile");All();
            Program.PumpUntil(()=>Rows().Length==PositionCount,"actual ungrouped rows");
            var source=grid.ItemsSource;var all=Rows();
            decimal Left(SqlServerActs.ActSheetRow p)=>p.OutOfKp?0m:p.QtyByKp-p.ClosedByOthers-p.LineQty;
            decimal Amount(SqlServerActs.ActSheetRow p)=>p.LineId.HasValue?decimal.Round(p.LineQty*p.LinePrice,2,MidpointRounding.AwayFromZero):0m;
            Need(all.Length==native.Count&&all.Select(r=>r.PositionId).Distinct().Count()==native.Count&&all.All(r=>native.TryGetValue(r.PositionId,out var p)&&
                r.InAct==p.LineId.HasValue&&r.NowValue==p.LineQty&&r.LeftRaw==Left(p)&&r.AmountRaw==Amount(p)&&r.Unit==p.Unit&&r.OutOfKp==p.OutOfKp),"native grouping row evidence differs");
            (string Name,string Unit) Key(KsRowVm row)=>MaterialsMerge.IdentityKey(native[row.PositionId].Name,native[row.PositionId].Unit);
            KsRowVm[] In()=>all.Where(r=>native[r.PositionId].LineId.HasValue).ToArray();
            KsRowVm[] Outside()=>all.Where(r=>native[r.PositionId] is {LineId:null,OutOfKp:false} p&&p.QtyByKp-p.ClosedByOthers>0.000001m).ToArray();
            var recorded=In();var outstanding=Outside();Need(recorded.Length==192&&outstanding.Length>0,"no exact native filter sample");
            var expectedAll=all.Where(r=>!r.OutOfKp).GroupBy(Key).Where(g=>g.Count()>1).ToArray();
            Need(expectedAll.Length>0&&expectedAll.Any(g=>g.Any(r=>!r.InAct)&&g.Any(r=>r.InAct)),"native fixture lacks a genuine mixed filter group");
            var collection=CollectionViewSource.GetDefaultView(source);
            (int Groups,int Repeated,int Rows) CheckGroups(KsRowVm[] eligible,string phase)
            {
                Need(ReferenceEquals(grid.ItemsSource,source)&&ReferenceEquals(CollectionViewSource.GetDefaultView(grid.ItemsSource),collection)&&same.IsChecked==true&&M(view,"_actSameGroupEnabled") is true,"actual grouping replaced canonical source or owner");
                var desired=eligible.Where(r=>!r.OutOfKp).GroupBy(Key).ToDictionary(g=>g.Key,g=>g.ToArray());
                var seen=new HashSet<KsRowVm>(ReferenceEqualityComparer.Instance);int groups=0,repeated=0;
                Need(collection.Groups is not null,"actual grouping view has no groups");
                foreach(var item in collection.Groups!)
                {
                    Need(item is CollectionViewGroup {Name:ActsEditorView.ActSameGroupHeader},"actual unexpected WPF group identity");
                    var g=(CollectionViewGroup)item;var header=(ActsEditorView.ActSameGroupHeader)g.Name;
                    var members=g.Items.OfType<KsRowVm>().ToArray();Need(members.Length==g.ItemCount&&members.Length>0&&members.All(r=>!r.IsSection&&seen.Add(r)),"actual physical group contains hidden heading or duplicate member");
                    var first=members[0];var p=native[first.PositionId];groups++;
                    if(p.OutOfKp){Need(members.Length==1&&header.Key is null&&header.Caption==first.Name,"extra row coalesced with an ordinary group");continue;}
                    var key=Key(first);Need(desired.TryGetValue(key,out var expected)&&members.SequenceEqual(expected,ReferenceEqualityComparer.Instance),"actual group physical membership/order differs from native root identity");
                    Need(header.Key==(members.Length>1?key:((string Name,string Unit)?)null)&&header.Caption==p.Name+" · "+p.Unit,"actual group key/header differs");
                    if(members.Length==1)continue;
                    repeated++;
                    var rows=members.Select(r=>native[r.PositionId]).ToArray();
                    string totals=$"В акте: {KsQuantityDisplay.Display(rows.Sum(n=>n.LineQty))}   ·   Остаток: {KsQuantityDisplay.Display(rows.Sum(Left))}   ·   {Money.Format(rows.Sum(Amount))} ₽";
                    Need(header.Totals==totals,"actual group totals differ from native signed rows");
                }
                Need(groups==desired.Count+eligible.Count(r=>r.OutOfKp)&&seen.SetEquals(eligible)&&Rows().ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(eligible),"actual group/filter contains stale or omitted positions");
                var selected=GridSelectionScope.Rows(grid).OfType<KsRowVm>().ToArray();Need(selected.All(seen.Contains),"actual grouping retained a hidden selected position");
                Console.WriteLine($"FINAL_KS_SAME_GROUPS_WITNESS phase={phase} groups={groups} repeated={repeated} rows={seen.Count} exact_totals=True selection_visible=True");return(groups,repeated,seen.Count);
            }
            Toggle(same,true);var grouped=CheckGroups(all,"all");Need(grouped.Repeated==expectedAll.Length,"actual group count differs from native duplicate groups");
            // Select one native remainder outside the current signed act; the next
            // filter must remove it from both the group view and selected scope.
            var hidden=outstanding[0];var qty=grid.Columns.Single(c=>Equals(c.Header,"В этом акте"));
            grid.ScrollIntoView(hidden,qty);grid.UpdateLayout();Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            Need(grid.IsVisible&&GridSelectionScope.SelectSingleCell(grid,new(hidden,qty))&&GridSelectionScope.Rows(grid).SequenceEqual(new object[]{hidden}),"cannot select exact native outside-act row in grouped grid");
            Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            Need(GridSelectionScope.Rows(grid).SequenceEqual(new object[]{hidden}),"actual grouped native selection not settled");
            Toggle(inAct,true);var signedGroups=CheckGroups(recorded,"in_act");
            Need(!GridSelectionScope.Rows(grid).Contains(hidden),"actual filter retained selected excluded row");
            Toggle(outside,true);Need(inAct.IsChecked!=true&&rest.IsChecked!=true,"actual outside-act group filter not exclusive");
            var outsideGroups=CheckGroups(outstanding,"outside_act");
            All();var restored=CheckGroups(all,"restored");Need(restored==grouped,"actual group restoration differs");
            Toggle(same,false);Need(collection.GroupDescriptions?.Count==0&&ReferenceEquals(grid.ItemsSource,source)&&Rows().SequenceEqual(all,ReferenceEqualityComparer.Instance),"actual grouping OFF did not restore original ungrouped references/order");
            Need(signed.IsChecked==true&&!signed.IsEnabled&&((TextBlock)view.FindName("TotalValue")).Text==Money.Format(act.Total)&&view.ScopedReadCursor!.IsSameCompletedCheckpoint(baseline.Cursor),"group/filter changed signed owner or amounts");
            Console.WriteLine($"FINAL_KS_SAME_GROUPS_ACTUAL_PASS groups={grouped.Groups} repeated={grouped.Repeated} rows={grouped.Rows} in_act_groups={signedGroups.Groups} in_act_rows={signedGroups.Rows} outside_groups={outsideGroups.Groups} outside_rows={outsideGroups.Rows} stale_selection=False restore=True");return 0;
            }
            finally
            {
                var terminal=Read(cs,lease.Nonce);VerifyRaw(baseline,terminal,Before,0);
                Need(terminal.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&!File.Exists(marker),"read-only grouping changed native checkpoint or marker");
                Console.WriteLine($"FINAL_KS_SAME_GROUPS_NATIVE_TERMINAL journal={terminal.Journal} raw_graph_unchanged=True native_cells={terminal.Cells.Count} marker=False");
            }
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{host?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
