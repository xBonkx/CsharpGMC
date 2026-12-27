using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static partial class RuntimeKsVolumeFinalQaChecks
{
    // Real individual signed KS-2 position filters/search/selection. This is
    // distinct from the contract progress report; all native volumes stay read-only.
    internal static int RunFilters(string manifestPath)
    {
        Application? app=null;Window? host=null;var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact reviewed signed filter fixture only");
            string marker=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,"finalQAKsVolume-attempt.json");Need(!File.Exists(marker),"consumed mutation fixture");
            var target=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);Need(doc.ObjectId==ObjectId&&doc.CompanyId==Company&&doc.Kind==Kind&&doc.Positions==PositionCount&&doc.LegalIdentity?.AgreementId==Agreement,"native filter owner differs");
            var baseline=Read(cs,lease.Nonce);Need(baseline.Journal==0&&baseline.Lines==LineCount&&baseline.Cells[("line",Line,"qty")].MatchesNative((double)Before),"native baseline not pristine");
            try
            {
            string scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-ks-filters-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(scratch);EstimateUiSettings.CheckProfileDirectory=scratch;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();var view=new ActsEditorView();
            host=new Window{Content=view,Width=1250,Height=820,ShowInTaskbar=false};host.Show();host.Activate();view.ShowActSelector(true);
            var bind=view.BindOwnedSchema32ReadOnlyAsync(cs,lease.Nonce,Document,doc.Title,1);
            Program.PumpUntil(()=>bind.IsCompleted,"open exact signed KS2 filter owner");bind.GetAwaiter().GetResult();
            Program.PumpUntil(()=>view.SelectedActId==1&&view.ScopedReadCursor is {IsPartial:false}&&view.CanNavigateWorkspace&&!view.HasCacheActivity,"native KS2 filter ready");
            var signed=(CheckBox)view.FindName("SignedCheck");var grid=(DataGrid)view.FindName("ActGrid");
            var act=view.ActsSnapshot.Single(a=>a.Id==1&&a.ContractId==Document);
            Need(act is {Signed:true,Lines:192}&&signed.IsChecked==true&&!signed.IsEnabled&&M(view,"_scopedEditable") is false&&M(view,"_scopedInputs") is null&&view.ScopedReadCursor!.IsSameCompletedCheckpoint(baseline.Cursor),"actual signed owner differs");
            var sheet=(SqlServerActs.ActSheetData)M(view,"_sheet")!;
            Need(sheet.NativeOwner==(Document,1)&&sheet.Form==Form&&sheet.Positions.Count==PositionCount,"actual signed sheet differs");
            var native=sheet.Positions.ToDictionary(p=>p.PositionId);
            var same=(ToggleButton)view.FindName("SamePositionsToggle");var inAct=(ToggleButton)view.FindName("OnlyActToggle");
            var rest=(ToggleButton)view.FindName("OnlyRestToggle");var outside=(ToggleButton)view.FindName("OnlyRestOutsideToggle");
            var allButton=(Button)view.FindName("AllPositionsButton");var search=(TextBox)view.FindName("SearchBox");
            var clear=CostTabToolbarChecks.Walk<Button>(view).Single(b=>AutomationProperties.GetName(b)=="Очистить поиск");
            void Toggle(ToggleButton control,bool wanted)
            {
                Need(control.IsEnabled&&control.IsVisible,"actual filter unavailable "+control.Name);
                if(control.IsChecked!=wanted)((IToggleProvider)new ToggleButtonAutomationPeer(control).GetPattern(PatternInterface.Toggle)!).Toggle();
                Program.PumpUntil(()=>control.IsChecked==wanted,"actual filter state "+control.Name);
            }
            void Search(string query)
            {
                Need(search.IsEnabled&&search.IsVisible,"actual search unavailable");
                ((IValueProvider)new TextBoxAutomationPeer(search).GetPattern(PatternInterface.Value)!).SetValue(query);
                Program.PumpUntil(()=>search.Text==query&&M(view,"_actSearchPending") is false,"actual debounce/search completion");
            }
            KsRowVm[] Rows()=>grid.Items.OfType<KsRowVm>().Where(r=>!r.IsSection).ToArray();
            Toggle(same,false);if(search.Text.Length>0)Search("");Click(allButton);
            Program.PumpUntil(()=>inAct.IsChecked!=true&&rest.IsChecked!=true&&outside.IsChecked!=true&&Rows().Length==PositionCount,"actual all positions filter");
            var all=Rows();Need(all.Length==native.Count&&all.Select(r=>r.PositionId).Distinct().Count()==native.Count&&all.All(r=>native.TryGetValue(r.PositionId,out var p)&&
                r.InAct==p.LineId.HasValue&&r.NowValue==p.LineQty&&r.RestRaw==(p.OutOfKp?0m:p.QtyByKp-p.ClosedByOthers)&&r.Unit==p.Unit),"actual row operands differ from native signed sheet");
            KsRowVm[] Expect(Func<SqlServerActs.ActSheetRow,bool> predicate)=>all.Where(r=>predicate(native[r.PositionId])).ToArray();
            void Exact(KsRowVm[] expected,string reason)=>Program.PumpUntil(()=>Rows().SequenceEqual(expected,ReferenceEqualityComparer.Instance),reason);
            var recorded=Expect(p=>p.LineId.HasValue);var remaining=Expect(p=>p.LineId.HasValue||!p.OutOfKp&&p.QtyByKp-p.ClosedByOthers>0.000001m);
            var outsideRows=Expect(p=>!p.LineId.HasValue&&!p.OutOfKp&&p.QtyByKp-p.ClosedByOthers>0.000001m);
            Need(recorded.Length==192&&remaining.Length>=recorded.Length&&outsideRows.Length>0&&outsideRows.Length<all.Length,"fixture does not contain useful exact filter boundaries");
            Toggle(inAct,true);Exact(recorded,"actual only-act filter");
            Toggle(rest,true);Exact(recorded,"actual intersected in-act/rest filter");
            Click(allButton);Exact(all,"actual reset from combined filters");Toggle(rest,true);Exact(remaining,"actual remainder filter retains today's act");
            Toggle(outside,true);Need(inAct.IsChecked!=true&&rest.IsChecked!=true,"actual outside-act filter not exclusive");Exact(outsideRows,"actual outside-act remaining filter");
            string absent="qaabsent"+Guid.NewGuid().ToString("N");Need(!sheet.Positions.Any(p=>p.Name.Contains(absent,StringComparison.OrdinalIgnoreCase))&&
                !sheet.Systems.Any(s=>s.Label.Contains(absent,StringComparison.OrdinalIgnoreCase)),"unexpected sentinel match");
            Search(absent);Exact([],"actual absent search with filter");Click(allButton);
            Program.PumpUntil(()=>inAct.IsChecked!=true&&rest.IsChecked!=true&&outside.IsChecked!=true&&search.Text==absent&&Rows().Length==0,"actual all positions keeps search");
            Click(clear);Program.PumpUntil(()=>search.Text.Length==0&&M(view,"_actSearchPending") is false,"actual clear search");Exact(all,"actual clear restores original positions");
            var hit=recorded.Where(r=>!string.IsNullOrWhiteSpace(r.Name)&&r.Name.Length is >=4 and <=150&&r.Name==r.Name.Trim()&&!r.Name.Any(char.IsControl)).GroupBy(r=>r.Name,StringComparer.Ordinal).First(g=>g.Count()==1).Single();
            Search(hit.Name);Need(Rows().Any(r=>ReferenceEquals(r,hit))&&Rows().Length<all.Length,"actual positive search missing the native named position or no narrowing");int matched=Rows().Length;
            Click(clear);Program.PumpUntil(()=>search.Text.Length==0&&M(view,"_actSearchPending") is false,"actual clear positive search");Exact(all,"actual clear restores all rows, references and order");
            Console.WriteLine($"FINAL_KS_FILTERS_WITNESS rows={all.Length} in_act={recorded.Length} remaining={remaining.Length} outside={outsideRows.Length} positive_search={matched} clear=True");
            Toggle(inAct,true);Exact(recorded,"actual only-act filter before selection");
            var first=recorded.First(r=>native[r.PositionId].LineQty>0m);var second=recorded.FirstOrDefault(r=>r.PositionId!=first.PositionId&&native[r.PositionId].LineQty>0m&&
                !string.Equals(native[r.PositionId].Unit,native[first.PositionId].Unit,StringComparison.OrdinalIgnoreCase))??recorded.First(r=>r.PositionId!=first.PositionId&&native[r.PositionId].LineQty>0m);
            Program.PumpUntil(()=>!view.HasCacheActivity&&M(view,"_building") is false&&M(view,"_actSearchPending") is false&&M(view,"_actSelectionQtyQueued") is false,"actual signed filter settled before selection");
            Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            int selectedEvents=0;grid.SelectedCellsChanged+=(_,_)=>selectedEvents++;
            var qty=grid.Columns.Single(c=>Equals(c.Header,"В этом акте"));grid.ScrollIntoView(first,qty);grid.UpdateLayout();
            Program.PumpUntil(()=>grid.ItemContainerGenerator.ContainerFromItem(first) is DataGridRow,"real signed selected quantity cell");
            grid.CurrentCell=new(first,qty);
            if(grid.SelectionUnit==DataGridSelectionUnit.FullRow)
            {grid.UnselectAll();grid.SelectedItems.Add(first);grid.SelectedItems.Add(second);}
            else {Need(GridSelectionScope.SelectSingleCell(grid,new(first,qty)),"real first quantity selection failed");grid.SelectedCells.Add(new(second,qty));}
            var expectedIds=new[]{first.PositionId,second.PositionId}.ToHashSet();
            KsRowVm[] Selected()=>GridSelectionScope.Rows(grid).OfType<KsRowVm>().ToArray();
            bool ExactIds(KsRowVm[] rows)=>rows.Length==2&&rows.Select(r=>r.PositionId).ToHashSet().SetEquals(expectedIds);
            var initial=Selected();Need(ExactIds(initial),"real selected quantity scope differs before dispatcher settle");
            Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            var selected=Selected();var actualRows=(IEnumerable<KsRowVm>)typeof(ActsEditorView).GetMethod("ActSelectedRows",Members)!.Invoke(view,null)!;
            var actual=actualRows.Where(r=>!r.IsSection).ToArray();
            var selection=(TextBlock)view.FindName("SelectionQty");
            bool exactScope=ExactIds(selected)&&ExactIds(actual)&&actual.SequenceEqual(selected,ReferenceEqualityComparer.Instance);
            bool orderChanged=!initial.SequenceEqual(selected,ReferenceEqualityComparer.Instance);
            string expectedSelection=KsSelectionQuantity.Describe(selected.Select(r=>(native[r.PositionId].Unit,native[r.PositionId].LineQty)),CultureInfo.CurrentCulture);
            var strip=(Grid)view.FindName("ActTotalsStrip");var editor=(Grid)view.FindName("EditorRoot");
            bool exactText=selection.Text==expectedSelection;
            Console.WriteLine($"FINAL_KS_SELECTION_WITNESS events={selectedEvents} scoped={selected.Length} actual={actual.Length} exact_ids_order={exactScope} order_changed={orderChanged} building={M(view,"_building")} queued={M(view,"_actSelectionQtyQueued")} same_group={M(view,"_actSameGroupEnabled")} editor_visible={editor.IsVisible} strip_visible={strip.IsVisible} selection_visibility={selection.Visibility} selection_visible={selection.IsVisible} text_len={selection.Text.Length} expected_len={expectedSelection.Length} exact_text={exactText}");
            Need(exactScope&&selectedEvents>0&&M(view,"_building") is false&&M(view,"_actSelectionQtyQueued") is false&&selection.IsVisible&&exactText,"settled actual two-row quantity selection scope, visible total or canonical native text differs");
            if(grid.SelectionUnit==DataGridSelectionUnit.FullRow)grid.UnselectAll();else grid.UnselectAllCells();
            Program.PumpUntil(()=>!selection.IsVisible&&selection.Text.Length==0&&Selected().Length==0,"actual cleared quantity selection");
            Click(allButton);Exact(all,"actual all positions after quantity selection");
            Need(signed.IsChecked==true&&!signed.IsEnabled&&((TextBlock)view.FindName("TotalValue")).Text==Money.Format(act.Total)&&view.ScopedReadCursor!.IsSameCompletedCheckpoint(baseline.Cursor),"filter/search changed signed display owner or totals");
            Console.WriteLine($"FINAL_KS_FILTER_ACTUAL_PASS rows={all.Length} in_act={recorded.Length} remaining={remaining.Length} outside={outsideRows.Length} positive_search={matched} selected=2 raw_unit_labels={(first.Unit==second.Unit?1:2)} clear=True");return 0;
            }
            finally
            {
                var terminal=Read(cs,lease.Nonce);VerifyRaw(baseline,terminal,Before,0);
                Need(terminal.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&!File.Exists(marker),"read-only filter changed native checkpoint or created mutation marker");
                Console.WriteLine($"FINAL_KS_FILTER_NATIVE_TERMINAL journal={terminal.Journal} raw_graph_unchanged=True native_cells={terminal.Cells.Count} marker=False");
            }
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{host?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
