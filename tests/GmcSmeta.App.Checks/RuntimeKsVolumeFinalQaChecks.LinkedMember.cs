using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static partial class RuntimeKsVolumeFinalQaChecks
{
    // Actual KS-3 member to linked KS-2 navigation: use the exact routed mouse
    // gesture on a mounted, hit-tested row; never invoke its private delegate.
    internal static int RunLinkedMember(string manifestPath)
    {
        Application? app=null;Window? host=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var cfg=manifest.RootElement;
            string cs=cfg.GetProperty("ConnectionString").GetString()!,server=cfg.GetProperty("Server").GetString()!;
            Need(cfg.GetProperty("Database").GetString()==Database&&Guid.Parse(cfg.GetProperty("DatabaseGuid").GetString()!)==DatabaseGuid&&
                new SqlConnectionStringBuilder(cs).InitialCatalog==Database&&server==Environment.MachineName,"exact reviewed disposable linked member copy only");
            string marker=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!,"finalQAKsVolume-attempt.json");Need(!File.Exists(marker),"consumed mutation fixture");
            var target=new SqlRuntimeInstallTarget(cs,server,Database,DatabaseGuid);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);Need(doc.ObjectId==ObjectId&&doc.CompanyId==Company&&doc.Kind==Kind&&doc.Positions==PositionCount&&doc.LegalIdentity?.AgreementId==Agreement,"exact legal group owner differs");
            var baseline=Read(cs,lease.Nonce);Need(baseline.Journal==0&&baseline.Lines==LineCount&&baseline.Cells[("line",Line,"qty")].MatchesNative((double)Before),"native baseline not pristine");
            SqlServerKsContractScope.Scope? legalBaseline=null;
            IReadOnlyList<SqlServerKsPrintData.Line>? annexLines=null;
            try
            {
            string scratch=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-finalqa-ks-linked-member-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(scratch);EstimateUiSettings.CheckProfileDirectory=scratch;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();var workspace=new ContractActsWorkspace();
            host=new Window{Content=workspace,Width=1250,Height=820,ShowInTaskbar=false};host.Show();host.Activate();
            var binding=new ContractActsWorkspace.ProgressExportBinding(doc,doc.Title,lease.Cursor);
            workspace.BindOwnedKs2(cs,lease.Nonce,Document,doc.Title,lease.Cursor,()=>binding);
            var editor=(ActsEditorView)workspace.FindName("EmbeddedEditor");
            Program.PumpUntil(()=>host.IsActive&&editor.CanNavigateWorkspace&&editor.ScopedReadCursor is {IsPartial:false}&&
                M(workspace,"_allActs") is AllContractActsWindow loadedOverview&&!loadedOverview.IsBusy&&M(loadedOverview,"CanUseTree") is true,"actual native KS tree ready");
            var overview=(AllContractActsWindow)M(workspace,"_allActs")!;var tree=(TreeView)overview.FindName("ActsTree");
            if(!tree.IsVisible)
            {
                var toggle=(ToggleButton)workspace.FindName("WorkspaceTreeToggle");Need(toggle.IsVisible&&toggle.IsEnabled,"real tree toggle unavailable");
                ((IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
                Program.PumpUntil(()=>tree.IsVisible,"real tree shown");
            }
            var scope=(SqlServerKsContractScope.Scope)M(overview,"_scope")!;
            Console.WriteLine($"FINAL_KS_GROUP_INVENTORY owner={scope.SelectedDocumentId} agreement={scope.LegalAgreementId} docs={string.Join(",",scope.Documents.Select(d=>d.Id))} acts={scope.Acts.Count} local={string.Join(";",scope.Acts.Where(a=>a.ContractId==Document).OrderBy(a=>a.Id).Select(a=>$"{a.Id}/{a.Signed}/{a.Lines}"))}");
            // The all-report export count is not the overview's legal member
            // count. Prove actual complete legal scope independently instead.
            Need(scope.SelectedDocumentId==Document&&scope.LegalAgreementId==Agreement&&scope.Acts.Count==12&&
                scope.Documents.Select(d=>d.Id).OrderBy(id=>id).SequenceEqual(new long[]{9,10,11,12})&&scope.Documents.All(d=>d.ObjectId==ObjectId)&&
                scope.Acts.Where(a=>a.ContractId==Document).Select(a=>(a.Id,a.Signed,a.Lines)).OrderBy(v=>v.Id).SequenceEqual(
                new (long,bool,int)[]{(1,true,192),(3,true,119),(5,true,24),(6,false,547),(10054,false,147)}),"exact native local group inventory differs");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(System.Data.IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
                var independent=SqlServerKsContractScope.Read(conn,Document,32,default,tx,requireOverview:true);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&scope.Storage is not null&&scope.Storage==independent.Storage&&
                    SqlServerKsContractScope.MatchesGroupWrite(scope,independent),"displayed legal group inventory differs from independent complete native scope");
                legalBaseline=independent;
                tx.Commit();
            }
            const long annex=9, memberId=2;const int memberLines=13;
            const string groupHash="6B86B273FF34FCE19D6B804EFF5A3F5747ADA4EAA22F1D49C01E52DDB7875B4B";
            var group=tree.Items.OfType<Ks3GroupVm>().Single(g=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(g.Info.Key)))==groupHash);
            var nativeGroup=KsWorkspaceProjection.Build(legalBaseline!.Acts).Single(g=>g.Key==group.Info.Key);
            var nativeReport=KsGroupReport.Calculate(legalBaseline,group.Info.Key,selectedDocumentOnly:false);
            Need(group.Info.Signed&&nativeGroup.Signed&&group.Info.Acts.SequenceEqual(nativeGroup.Acts)&&
                nativeGroup.Acts.Select(a=>(a.ContractId,a.Id,a.Signed,a.Lines)).SequenceEqual(new (long,long,bool,int)[]{(10,1,true,192),(annex,memberId,true,memberLines)})&&
                nativeGroup.Acts.All(a=>a.Date==new DateTime(2026,7,17)&&a.ExplicitKs3Date is null)&&
                nativeReport.Date==new DateTime(2026,7,17)&&nativeReport.PeriodNet==2968862.70m&&nativeReport.PeriodVat==653149.79m&&nativeReport.PeriodGross==3622012.49m,
                "exact signed annex group membership or native amounts differ");
            var content=(ContentControl)workspace.FindName("EditorGroupHost");
            KsGroupReportWindow OpenGroupCard()
            {
                tree.UpdateLayout();Program.PumpUntil(()=>tree.ItemContainerGenerator.ContainerFromItem(group) is TreeViewItem,"actual group tree row");
                var node=(TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(group);node.BringIntoView();
                ((ISelectionItemProvider)new TreeViewItemAutomationPeer(node).GetPattern(PatternInterface.SelectionItem)!).Select();
                Program.PumpUntil(()=>content.Content is KsGroupReportWindow mounted&&mounted.IsEmbeddedInstalled&&mounted.GroupKey==group.Info.Key&&
                    M(mounted,"_package") is SqlServerKsPrintData.Package&&((Button)mounted.FindName("ExportButton")).IsEnabled&&
                    ReferenceEquals(tree.SelectedItem,group),"actual signed report card and tree selection");
                var card=(KsGroupReportWindow)content.Content;
                Need(card.IsScopedReadOnly&&card.IsSavedGroup&&M(card,"_historyInspection") is false&&card.SourceDocumentId==Document&&
                    ReferenceEquals(tree.SelectedItem,group),"actual signed group card owner differs");
                return card;
            }
            var report=OpenGroupCard();var package=(SqlServerKsPrintData.Package)M(report,"_package")!;
            var independentRead=SqlServerKsPrintData.ReadOwnedGroupAsync(cs,lease.Nonce,package.ReadCursor!,Document,group.Info.Key);
            Program.PumpUntil(()=>independentRead.IsCompleted,"independent exact group print source");var expected=independentRead.GetAwaiter().GetResult();
            Need(expected.ReadCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&expected.Scope.Storage==legalBaseline.Storage&&
                SqlServerKsContractScope.MatchesGroupWrite(legalBaseline,expected.Scope)&&expected.Report.Acts.SequenceEqual(nativeGroup.Acts)&&
                expected.Report==nativeReport with {Acts=expected.Report.Acts,Previous=expected.Report.Previous}&&
                expected.Report.Previous.SequenceEqual(nativeReport.Previous)&&expected.Lines.Count==205&&expected.LinesFor(memberId).Count==memberLines,
                "independent exact annex report differs from native legal group");
            void RequireCard(SqlServerKsPrintData.Package card)
            {
                Need(card.ReadCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&card.Scope.Storage==legalBaseline.Storage&&
                    SqlServerKsContractScope.MatchesGroupWrite(legalBaseline,card.Scope)&&
                    card.Report==expected.Report with {Acts=card.Report.Acts,Previous=card.Report.Previous}&&
                    card.Report.Acts.SequenceEqual(expected.Report.Acts)&&card.Report.Previous.SequenceEqual(expected.Report.Previous)&&
                    card.Lines.SequenceEqual(expected.Lines)&&card.Requisites==expected.Requisites,"actual group card differs from independent native report");
            }
            RequireCard(package);
            var member=package.Report.Acts.Single(a=>a.ContractId==annex&&a.Id==memberId);
            annexLines=expected.LinesFor(memberId);
            SqlServerActs.ActSheetData nativeSheet;
            // No invented annex position or foreign legal target. Require the exact
            // signed print witness and its root projection in one native Snapshot
            // before clicking. Refusal here is not a UI/navigation failure.
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(System.Data.IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
                SqlServerKsPrintData.RequireLinkedReportLines(conn,tx,annex,memberId,annexLines,default);
                nativeSheet=SqlServerActs.ActSheet(conn,memberId,annex,transaction:tx);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&nativeSheet.NativeOwner==(annex,memberId)&&
                    nativeSheet.Positions.Count(p=>p.LineId is not null)==memberLines&&
                    SqlServerKsPrintData.SameLinkedReportSheet(annexLines,nativeSheet.Positions,default),"native linked annex root sheet differs from actual signed print lines");
                tx.Commit();
            }
            var table=(DataGrid)report.FindName("ActGrid");Need(table.IsReadOnly&&table.Items.OfType<SqlServerActs.ActInfo>().SequenceEqual(package.Report.Acts),"actual report member table differs");
            var column=table.Columns.Single(c=>Equals(c.Header,"КС-2"));table.ScrollIntoView(member,column);table.UpdateLayout();
            Program.PumpUntil(()=>GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(table,member,column) is not null,"actual hit-tested annex member cell");
            var cell=GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(table,member,column)!;
            Need(host.IsActive&&report.IsVisible&&ReferenceEquals(content.Content,report)&&ReferenceEquals(cell.DataContext,member)&&
                ItemsControl.ContainerFromElement(table,cell) is DataGridRow row&&ReferenceEquals(row.Item,member),"actual annex member row owner/mount differs");
            // Real routed row selection first, then the actual double-click.
            // Leave all native admission callbacks and production guards unchanged.
            GridEditingChecks.Click(cell,1);Program.PumpUntil(()=>ReferenceEquals(table.SelectedItem,member),"actual annex member row selection");
            Need(ReferenceEquals(content.Content,report)&&report.IsEmbeddedInstalled,"annex member owner changed after selection");
            Program.PumpUntil(()=>GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(table,member,column) is not null,"actual hit-tested annex member after selection");
            cell=GmcSmeta.App.Checks.ScopedEnterHarness.VisibleCell(table,member,column)!;
            Need(ReferenceEquals(cell.DataContext,member)&&ReferenceEquals(table.SelectedItem,member)&&
                ItemsControl.ContainerFromElement(table,cell) is DataGridRow selectedRow&&ReferenceEquals(selectedRow.Item,member),"annex member changed after selection");
            int doubleClicks=0;table.AddHandler(Control.MouseDoubleClickEvent,new MouseButtonEventHandler((_,_)=>doubleClicks++),handledEventsToo:true);
            GridEditingChecks.Click(cell,2);Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            Console.WriteLine($"FINAL_KS_LINKED_MEMBER_GESTURE routed_double_clicks={doubleClicks} prior_card_replaced={!ReferenceEquals(content.Content,report)} prior_closed={M(report,"_closed")} member={annex}/{memberId}/{memberLines}");
            Need(doubleClicks>0,"test did not deliver an actual routed double-click; no conclusion about navigation");
            Program.PumpUntil(()=>content.Content is ActsEditorView linked&&!ReferenceEquals(linked,editor)&&linked.IsVisible&&
                linked.CanNavigateWorkspace&&linked.SelectedActId==memberId&&M(linked,"_publishedActId") is long published&&published==memberId&&
                M(linked,"_loadFailed") is false&&linked.ScopedReadCursor is {IsPartial:false},"actual linked annex KS2 ready");
            var view=(ActsEditorView)content.Content;var linkedOwner=M(view,"_ownedLinkedAct");var sheet=(SqlServerActs.ActSheetData)M(view,"_sheet")!;
            var details=(SqlServerActs.ActDetails)M(view,"_details")!;
            var selected=view.ActsSnapshot.Single(a=>a.ContractId==annex&&a.Id==memberId);
            var nativeMember=member with { SourceName="",PreviewKs3Group=null,ExplicitKs3Group=null,ExplicitKs3Date=null,Ks3OrderGroup=null,Ks3OrderIndex=null };
            Need(M(view,"_contractId") is int source&&source==annex&&linkedOwner is not null&&M(linkedOwner,"SourceDocumentId") is int targetSource&&targetSource==annex&&
                M(linkedOwner,"OverviewDocumentId") is int owner&&owner==Document&&M(linkedOwner,"AgreementId") is long agreement&&agreement==Agreement&&
                M(linkedOwner,"ExpectedAct") is SqlServerActs.ActInfo pinned&&pinned==nativeMember&&selected==nativeMember&&
                M(linkedOwner,"ExpectedReportLines") is IReadOnlyList<SqlServerKsPrintData.Line> pinnedLines&&pinnedLines.SequenceEqual(annexLines)&&
                view.ScopedReadCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&sheet.NativeOwner==(annex,memberId)&&
                details is {Signed:true}&&details.Id==memberId&&details.ContractId==annex&&
                sheet.Positions.SequenceEqual(nativeSheet.Positions)&&sheet.Systems.SequenceEqual(nativeSheet.Systems)&&
                SqlServerKsPrintData.SameLinkedReportSheet(annexLines,sheet.Positions,default),"linked reader native owner/sheet/13-line witness differs");
            var grid=(DataGrid)view.FindName("ActGrid");var signed=(CheckBox)view.FindName("SignedCheck");var pnr=(TextBox)view.FindName("PnrInput");
            Need(M(view,"_scopedEditable") is false&&M(view,"_scopedInputs") is null&&signed is {IsChecked:true,IsEnabled:false}&&
                !pnr.IsEnabled&&!view.CanCreateAct&&!report.IsEmbeddedInstalled&&M(report,"_closed") is true&&!editor.IsVisible&&
                ((TextBlock)view.FindName("TotalValue")).Text==Money.Format(selected.Total),"actual linked signed read-only controls or total differ");
            var recorded=sheet.Positions.Where(p=>p.LineId is not null).ToDictionary(p=>p.PositionId);
            var actualRows=grid.Items.OfType<KsRowVm>().Where(r=>!r.IsSection&&recorded.ContainsKey(r.PositionId)).ToArray();
            Need(actualRows.Length==memberLines&&actualRows.All(r=>r.NowValue==recorded[r.PositionId].LineQty)&&
                actualRows.Select(r=>r.PositionId).ToHashSet().SetEquals(recorded.Keys),"actual linked displayed rows differ from 13 native act lines");
            var editRow=actualRows.First();var qtyColumn=grid.Columns.Single(c=>Equals(c.Header,"В этом акте"));
            grid.ScrollIntoView(editRow,qtyColumn);grid.UpdateLayout();
            Program.PumpUntil(()=>grid.ItemContainerGenerator.ContainerFromItem(editRow) is DataGridRow,"actual linked signed quantity row");
            grid.CurrentCell=new DataGridCellInfo(editRow,qtyColumn);
            if(grid.SelectionUnit==DataGridSelectionUnit.Cell){grid.SelectedCells.Clear();grid.SelectedCells.Add(grid.CurrentCell);}else grid.SelectedItem=editRow;
            grid.Focus();Need(ReferenceEquals(grid.CurrentCell.Item,editRow)&&ReferenceEquals(grid.CurrentCell.Column,qtyColumn),"actual linked signed edit cell differs");
            var began=grid.BeginEdit();var activeEditor=GridEditInteraction.EditingCellContent(grid);
            if(began||activeEditor is not null){grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
            Need(!began&&activeEditor is null,"actual linked signed quantity editor opened");
            Program.PumpUntil(()=>tree.SelectedItem is Ks2RowVm act&&act.Info.ContractId==annex&&act.Id==memberId,"actual linked annex tree selection");
            // Real tree row selection back to KS-3. Require a new owner card,
            // not reusing its disposed predecessor or leaving the annex editor mounted.
            var restored=OpenGroupCard();var restoredPackage=(SqlServerKsPrintData.Package)M(restored,"_package")!;
            Need(!ReferenceEquals(restored,report)&&!view.IsVisible&&ReferenceEquals(content.Content,restored)&&restored.IsEmbeddedInstalled,
                "actual return left the prior annex or retired card mounted");
            RequireCard(restoredPackage);
            Console.WriteLine($"FINAL_KS_LINKED_MEMBER_ACTUAL_PASS overview={Document} annex={annex} act={memberId} lines={actualRows.Length} total={selected.Total} read_only=True begin_edit_refused=True tree_selection=True old_closed=True actual_return=True group_lines={restoredPackage.Lines.Count}");return 0;
            }
            finally
            {
                var terminal=Read(cs,lease.Nonce);VerifyRaw(baseline,terminal,Before,0);
                Need(terminal.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&!File.Exists(marker),"read-only linked member changed native checkpoint or marker");
                bool legalScopeUnchanged=false,annexLinesUnchanged=false;
                if(legalBaseline is not null)
                {
                    using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                    using var tx=conn.BeginTransaction(System.Data.IsolationLevel.Snapshot);
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
                    var legalTerminal=SqlServerKsContractScope.Read(conn,Document,32,default,tx,requireOverview:true);
                    var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                    Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&legalTerminal.Storage==legalBaseline.Storage&&
                        SqlServerKsContractScope.MatchesGroupWrite(legalBaseline,legalTerminal),"read-only linked member changed exact legal scope");
                    legalScopeUnchanged=true;
                    if(annexLines is not null)
                    {
                        SqlServerKsPrintData.RequireLinkedReportLines(conn,tx,9,2,annexLines,default);
                        annexLinesUnchanged=true;
                    }
                    tx.Commit();
                }
                Console.WriteLine($"FINAL_KS_LINKED_MEMBER_NATIVE_TERMINAL journal={terminal.Journal} raw_graph_unchanged=True native_cells={terminal.Cells.Count} legal_scope_unchanged={legalScopeUnchanged} annex_13_line_witness_unchanged={annexLinesUnchanged} marker=False");
            }
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{host?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
